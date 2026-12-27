#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Pvf;

public sealed class PvfArchive : IDisposable
{
	private readonly byte[]? _data;

	private readonly unsafe byte* _pointer;

	private readonly int _length;

	private readonly MemoryMappedFile? _map;

	private readonly MemoryMappedViewAccessor? _accessor;

	private readonly PvfSectionKeys _keys;

	private readonly PvfGroupItem[] _groups;

	/// <summary>只读映射时按页解出的 10KB 页保护，读取跨到保护段时用它们覆盖。</summary>
	private readonly byte[][]? _guards;

	private readonly Dictionary<int, byte[]> _chunks = new Dictionary<int, byte[]>();

	private readonly Queue<int> _chunkOrder = new Queue<int>();

	private long _chunkBytes;

	private const long MaxChunkBytes = 67108864L;

	private readonly Lock _chunkGate = new Lock();

	private readonly int _fileTableOffset;

	private readonly int _bodyOffset;

	private readonly Lock _indexGate = new Lock();

	private ulong[]? _pathHashes;

	private int[]? _pathIndices;

	private int _pathCount;

	private Dictionary<ulong, List<int>>? _pathCollisions;

	private int _disposed;

	public PvfArchiveFormat Format { get; }

	public PvfHeader Header { get; }

	public PvfStringPool Strings { get; }

	public int FileCount => Header.FileCount;

	public int ChunkCount => _groups.Length;

	public int BodyOffset => _bodyOffset;

	internal int CachedChunkCount
	{
		get
		{
			using (_chunkGate.EnterScope())
			{
				return _chunks.Count;
			}
		}
	}

	internal long CachedChunkBytes
	{
		get
		{
			using (_chunkGate.EnterScope())
			{
				return _chunkBytes;
			}
		}
	}

	internal bool IsDisposed => Volatile.Read(ref _disposed) != 0;

	private unsafe PvfArchive(byte[]? data, IntPtr pointer, int length, MemoryMappedFile? map, MemoryMappedViewAccessor? accessor, byte[][]? guards, PvfArchiveFormat format, PvfHeader header, PvfStringPool strings, PvfGroupItem[] groups, int fileTableOffset, int bodyOffset)
	{
		_data = data;
		_pointer = (byte*)pointer;
		_length = length;
		_map = map;
		_accessor = accessor;
		_guards = guards;
		Format = format;
		Header = header;
		Strings = strings;
		_groups = groups;
		_fileTableOffset = fileTableOffset;
		_bodyOffset = bodyOffset;
		_keys = PvfLayout.KeysFor(format);
	}

	private unsafe ReadOnlySpan<byte> Data
	{
		get
		{
			ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
			return (_data != null) ? _data.AsSpan() : new ReadOnlySpan<byte>(_pointer, _length);
		}
	}

	public static PvfArchive Open(string path)
	{
		ArgumentException.ThrowIfNullOrEmpty(path, "path");
		return OpenBytes(File.ReadAllBytes(path));
	}

	public static PvfArchive OpenClient115(string archivePath, string executablePath, string? sealedKeyPath = null)
	{
		ArgumentException.ThrowIfNullOrEmpty(archivePath, "archivePath");
		ArgumentException.ThrowIfNullOrEmpty(executablePath, "executablePath");
		string resolvedArchive = ResolveCaseInsensitivePath(archivePath);
		string resolvedExecutable = ResolveCaseInsensitivePath(executablePath);
		string resolvedSealedKey = ResolveSealedKeyPath(resolvedArchive, resolvedExecutable, sealedKeyPath);
		using FileStream fileStream = new FileStream(resolvedArchive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 131072, FileOptions.None);
		return OpenClient115Mapped(fileStream, resolvedExecutable, resolvedSealedKey, out _);
	}

	public static unsafe PvfArchive OpenClient115Mapped(FileStream archiveStream, string executablePath, string? sealedKeyPath, out Pvf115KeyMaterial keys)
	{
		ArgumentNullException.ThrowIfNull(archiveStream, "archiveStream");
		ArgumentException.ThrowIfNullOrEmpty(executablePath, "executablePath");
		string resolvedExecutable = ResolveCaseInsensitivePath(executablePath);
		string resolvedSealedKey = ResolveSealedKeyPath(archiveStream.Name, resolvedExecutable, sealedKeyPath);
		byte[] sealedKeys = File.ReadAllBytes(resolvedSealedKey);
		using FileStream fileStream = new FileStream(resolvedExecutable, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 131072, FileOptions.SequentialScan);
		using MemoryMappedFile exeMap = MemoryMappedFile.CreateFromFile(fileStream, null, 0L, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
		using MemoryMappedViewAccessor exeAccessor = exeMap.CreateViewAccessor(0L, 0L, MemoryMappedFileAccess.Read);
		byte* exePtr = null;
		exeAccessor.SafeMemoryMappedViewHandle.AcquirePointer(ref exePtr);
		MemoryMappedFile? archiveMap = null;
		MemoryMappedViewAccessor? archiveAccessor = null;
		byte* archivePtr = null;
		bool transferOwnership = false;
		try
		{
			ReadOnlySpan<byte> executable = new ReadOnlySpan<byte>(exePtr, checked((int)exeAccessor.Capacity));
			archiveMap = MemoryMappedFile.CreateFromFile(archiveStream, null, 0L, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
			archiveAccessor = archiveMap.CreateViewAccessor(0L, 0L, MemoryMappedFileAccess.Read);
			archiveAccessor.SafeMemoryMappedViewHandle.AcquirePointer(ref archivePtr);
			ReadOnlySpan<byte> span = new ReadOnlySpan<byte>(archivePtr, checked((int)archiveAccessor.Capacity));
			keys = Pvf115Container.ResolvePageKeys(span, executable, sealedKeys);
			byte[][] guards = BuildGuardPages(span, keys);
			byte[] header = new byte[48];
			ReadGuarded(span, guards, 0, header);
			if (TryOpen(span, null, (IntPtr)archivePtr, archiveMap, archiveAccessor, guards, header, PvfArchiveFormat.Paged115, out PvfArchive? archive, out string reason) && archive != null)
			{
				transferOwnership = true;
				return archive;
			}
			throw new PvfFormatException("the 115 container was unwrapped but the mapped archive did not open — " + reason);
		}
		finally
		{
			if (exePtr != null)
			{
				exeAccessor.SafeMemoryMappedViewHandle.ReleasePointer();
			}
			if (!transferOwnership)
			{
				if (archivePtr != null && archiveAccessor != null)
				{
					archiveAccessor.SafeMemoryMappedViewHandle.ReleasePointer();
				}
				archiveAccessor?.Dispose();
				archiveMap?.Dispose();
			}
		}
	}

	private static string ResolveSealedKeyPath(string? archivePath, string executablePath, string? sealedKeyPath)
	{
		if (!string.IsNullOrWhiteSpace(sealedKeyPath))
		{
			return ResolveCaseInsensitivePath(sealedKeyPath);
		}
		string? anchor = !string.IsNullOrWhiteSpace(archivePath) ? archivePath : executablePath;
		string dir = Path.GetDirectoryName(Path.GetFullPath(anchor)) ?? ".";
		return ResolveCaseInsensitiveFile(dir, "sk.dat");
	}

	private static string ResolveCaseInsensitivePath(string path)
	{
		if (File.Exists(path))
		{
			return path;
		}
		string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
		string fileName = Path.GetFileName(path);
		if (!string.IsNullOrEmpty(dir) && !string.IsNullOrEmpty(fileName) && Directory.Exists(dir))
		{
			return ResolveCaseInsensitiveFile(dir, fileName);
		}
		return path;
	}

	private static string ResolveCaseInsensitiveFile(string directory, string fileName)
	{
		string combined = Path.Combine(directory, fileName);
		if (!File.Exists(combined) && Directory.Exists(directory))
		{
			return Directory.EnumerateFiles(directory)
				.FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase)) ?? combined;
		}
		return combined;
	}

	public static PvfArchive OpenClient115Bytes(byte[] archive, ReadOnlySpan<byte> executable, ReadOnlySpan<byte> sealedKeys, out Pvf115KeyMaterial keys)
	{
		keys = Pvf115Container.Unprotect(archive, executable, sealedKeys);
		if (!TryOpen(archive, PvfArchiveFormat.Paged115, out PvfArchive? archive2, out string reason) || archive2 == null)
		{
			throw new PvfFormatException("the 115 container was unwrapped but the archive did not open — " + reason);
		}
		return archive2;
	}

	public static PvfArchive OpenBytes(byte[] data)
	{
		ArgumentNullException.ThrowIfNull(data, "data");
		if (data.Length < 48)
		{
			throw new PvfFormatException($"pvf archive is shorter than a header ({data.Length}B)");
		}
		List<string> list = new List<string>(PvfLayout.DetectionOrder.Length);
		PvfArchiveFormat[] detectionOrder = PvfLayout.DetectionOrder;
		foreach (PvfArchiveFormat pvfArchiveFormat in detectionOrder)
		{
			if (TryOpen(data, pvfArchiveFormat, out PvfArchive? archive, out string reason) && archive != null)
			{
				return archive;
			}
			list.Add($"{pvfArchiveFormat}: {reason}");
		}
		throw new PvfFormatException("pvf archive matches no known format — " + string.Join("; ", list));
	}

	public static bool TryOpen(byte[] data, PvfArchiveFormat format, out PvfArchive? archive, out string reason)
	{
		return TryOpen(data.AsSpan(), data, IntPtr.Zero, null, null, format, out archive, out reason);
	}

	public static bool TryOpen(ReadOnlySpan<byte> data, byte[]? owner, IntPtr pointer, MemoryMappedFile? map, MemoryMappedViewAccessor? accessor, PvfArchiveFormat format, out PvfArchive? archive, out string reason)
	{
		return TryOpen(data, owner, pointer, map, accessor, null, null, format, out archive, out reason);
	}

	public static bool TryOpen(ReadOnlySpan<byte> data, byte[]? owner, IntPtr pointer, MemoryMappedFile? map, MemoryMappedViewAccessor? accessor, byte[][]? guards, byte[]? headerBytes, PvfArchiveFormat format, out PvfArchive? archive, out string reason)
	{
		archive = null;
		PvfSectionKeys pvfSectionKeys = PvfLayout.KeysFor(format);
		byte[] array = ((headerBytes != null && headerBytes.Length >= 48) ? headerBytes : data.Slice(0, 48).ToArray());
		if (format == PvfArchiveFormat.LegacyNkpi)
		{
			PvfCipher.ApplyGuard(array);
		}
		PvfCipher.Transform(pvfSectionKeys.Header, array, pvfSectionKeys.Scheme, 2531011u);
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(array);
		if (num != 1768975214)
		{
			reason = $"bad magic 0x{num:X8}";
			return false;
		}
		PvfHeader header = ReadHeader(array);
		if (!header.HasNonNegativeSizes)
		{
			reason = "negative section size";
			return false;
		}
		try
		{
			archive = Build(data, owner, pointer, map, accessor, guards, format, pvfSectionKeys, header);
			reason = string.Empty;
			return true;
		}
		catch (PvfFormatException ex)
		{
			reason = ex.Message;
			return false;
		}
	}

	private static PvfHeader ReadHeader(ReadOnlySpan<byte> plain)
	{
		return new PvfHeader(
			BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(24, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(32, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(36, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(40, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(44, 4)));
	}

	private static PvfArchive Build(ReadOnlySpan<byte> data, byte[]? owner, IntPtr pointer, MemoryMappedFile? map, MemoryMappedViewAccessor? accessor, byte[][]? guards, PvfArchiveFormat format, PvfSectionKeys keys, PvfHeader header)
	{
		int start;
		int start2;
		int fileTableOffset;
		int left = (start = CheckedAdd(start2 = CheckedAdd((fileTableOffset = 48) + CheckedMultiply(header.FileCount, 24, "file table"), header.HashSize, "hash table"), header.NameSize, "name block"));
		int num = CheckedMultiply(header.GroupCount, 8, "group table");
		int num2 = CheckedAdd(left, num, "group table");
		if (num2 > data.Length || header.BodySize > data.Length - num2)
		{
			throw new PvfFormatException($"section sizes exceed the archive: body would end at {(long)num2 + (long)header.BodySize} but the file is {data.Length}B");
		}
		PvfStringPool strings = ReadStringPools(data, guards, start2, header.NameSize, keys);
		try
		{
			PvfGroupItem[] groups = ReadGroups(data, guards, start, num, keys, header.GroupCount);
			return new PvfArchive(owner, pointer, data.Length, map, accessor, guards, format, header, strings, groups, fileTableOffset, num2);
		}
		catch
		{
			strings.Dispose();
			throw;
		}
	}

	/// <summary>按页解出 115 容器的页保护（每 10MB 前 10KB），总量约 81×10KB。</summary>
	private static byte[][] BuildGuardPages(ReadOnlySpan<byte> data, Pvf115KeyMaterial keys)
	{
		int num = (int)(((long)data.Length + 10485760L - 1) / 10485760);
		byte[][] array = new byte[num][];
		for (int i = 0; i < num; i++)
		{
			long num2 = (long)i * 10485760L;
			int num3 = (int)Math.Min(10240L, data.Length - num2);
			num3 -= num3 % 16;
			if (num3 <= 0)
			{
				break;
			}
			array[i] = Pvf115Container.DecryptGuardPage(data.Slice((int)num2, num3), keys.PageKeys.AsSpan(i * 32, 32));
		}
		return array;
	}

	/// <summary>把原始映射里 [offset, offset+length) 读到 destination，并用页保护覆盖落在保护段内的部分。</summary>
	private static void ReadGuarded(ReadOnlySpan<byte> data, byte[][]? guards, int offset, Span<byte> destination)
	{
		data.Slice(offset, destination.Length).CopyTo(destination);
		if (guards == null || guards.Length == 0 || destination.Length == 0)
		{
			return;
		}
		int num = offset / 10485760;
		int num2 = (offset + destination.Length - 1) / 10485760;
		for (int i = num; i <= num2 && i < guards.Length; i++)
		{
			byte[]? array = guards[i];
			if (array != null)
			{
				long num3 = (long)i * 10485760L;
				long num4 = Math.Max(offset, num3);
				long num5 = Math.Min(offset + destination.Length, num3 + array.Length);
				if (num5 > num4)
				{
					array.AsSpan((int)(num4 - num3), (int)(num5 - num4)).CopyTo(destination.Slice((int)(num4 - offset)));
				}
			}
		}
	}

	private static byte[] ReadGuarded(ReadOnlySpan<byte> data, byte[][]? guards, int offset, int length)
	{
		byte[] array = new byte[length];
		ReadGuarded(data, guards, offset, array);
		return array;
	}

	private static PvfStringPool ReadStringPools(ReadOnlySpan<byte> data, byte[][]? guards, int offset, int length, PvfSectionKeys keys)
	{
		if (length < 16)
		{
			return new PvfStringPool(Array.Empty<byte>(), Array.Empty<byte>());
		}
		int cursor = 8;
		PvfPoolBuffer ansi = ReadPool(data, guards, offset, length, ref cursor, keys, keys.AnsiPool, keys.AnsiPoolSizeMask, "ansi");
		try
		{
			PvfPoolBuffer unicode = ReadPool(data, guards, offset, length, ref cursor, keys, keys.UnicodePool, keys.UnicodePoolSizeMask, "unicode");
			return new PvfStringPool(ansi, unicode);
		}
		catch
		{
			ansi.Dispose();
			throw;
		}
	}

	private static PvfPoolBuffer ReadPool(ReadOnlySpan<byte> data, byte[][]? guards, int blockOffset, int blockLength, ref int cursor, PvfSectionKeys keys, string key, uint sizeMask, string label)
	{
		if (cursor + 8 > blockLength)
		{
			return PvfPoolBuffer.Empty;
		}
		Span<byte> span = stackalloc byte[8];
		ReadGuarded(data, guards, blockOffset + cursor, span);
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(span);
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(4));
		cursor += 8;
		int num3 = (int)(num ^ sizeMask);
		if (num3 <= 0 || cursor + num3 > blockLength)
		{
			throw new PvfFormatException($"{label} string pool has an invalid compressed size {num3}");
		}
		byte[] array = ReadGuarded(data, guards, blockOffset + cursor, num3);
		cursor += num3;
		PvfCipher.Transform(key, array, keys.Scheme, 2531017u);
		int expectedSize = (int)num2 ^ num3;
		return InflatePool(array, expectedSize, label);
	}

	private static PvfGroupItem[] ReadGroups(ReadOnlySpan<byte> data, byte[][]? guards, int offset, int length, PvfSectionKeys keys, int count)
	{
		byte[] array = ReadGuarded(data, guards, offset, length);
		PvfCipher.Transform(keys.GroupTable, array, keys.Scheme, 2531011u);
		PvfGroupItem[] array2 = new PvfGroupItem[count];
		for (int i = 0; i < count; i++)
		{
			int num = i * 8;
			int num2 = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(num, 4));
			int num3 = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(num + 4, 4));
			if (num2 < 0 || num3 < 0)
			{
				throw new PvfFormatException($"group {i} has a negative size");
			}
			array2[i] = new PvfGroupItem(num2, num3);
		}
		return array2;
	}

	public int FindIndex(string archivePath)
	{
		ArgumentNullException.ThrowIfNull(archivePath, "archivePath");
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
		string text = NormalizePath(archivePath);
		if (text.Length == 0)
		{
			return -1;
		}
		EnsurePathIndex();
		ulong key = HashNormalized(text.AsSpan());
		if (TryLookupPath(key, out int value) && Matches(value, text))
		{
			return value;
		}
		if (_pathCollisions != null && _pathCollisions.TryGetValue(key, out List<int>? value2))
		{
			foreach (int item in value2)
			{
				if (Matches(item, text))
				{
					return item;
				}
			}
		}
		return -1;
	}

	private bool TryLookupPath(ulong hash, out int index)
	{
		index = -1;
		ulong[]? hashes = _pathHashes;
		if (hashes == null || _pathCount == 0 || _pathIndices == null)
		{
			return false;
		}
		int num = Array.BinarySearch(hashes, 0, _pathCount, hash);
		if (num < 0)
		{
			return false;
		}
		index = _pathIndices[num];
		return true;
	}

	private bool Matches(int index, string normalizedPath)
	{
		return string.Equals(NormalizePath(GetPath(index)), normalizedPath, StringComparison.Ordinal);
	}

	/// <summary>
	/// 提前把路径索引建好。索引是 625 万条全量扫描，原来在第一次 FindIndex 时才做，
	/// 等于首次进副本时临时卡顿 20 多秒；改为可按需预热并行建表。
	/// </summary>
	public void WarmPathIndex()
	{
		EnsurePathIndex();
	}

	private void EnsurePathIndex()
	{
		if (_pathHashes != null)
		{
			return;
		}
		using (_indexGate.EnterScope())
		{
			if (_pathHashes != null)
			{
				return;
			}
			int fileCount = FileCount;
			ulong[] array = new ulong[fileCount];
			int[] array2 = new int[fileCount];
			// 逐条 GetItem + 从名称池取路径是纯读操作，按核并行；单线程要 23s，8 核约 3-5s。
			Array.Fill(array2, -1);
			Parallel.For(0, fileCount, delegate(int i)
			{
				if (TryHashEntryPath(i, out ulong hash))
				{
					array[i] = hash;
					array2[i] = i;
				}
			});
			int num = 0;
			for (int i = 0; i < fileCount; i++)
			{
				int mapped = array2[i];
				if (mapped >= 0)
				{
					array[num] = array[i];
					array2[num] = mapped;
					num++;
				}
			}
			Array.Sort(array, array2, 0, num);
			Dictionary<ulong, List<int>>? dictionary = null;
			int num2 = 0;
			for (int j = 0; j < num; j++)
			{
				if (num2 > 0 && array[j] == array[num2 - 1])
				{
					dictionary ??= new Dictionary<ulong, List<int>>();
					if (!dictionary.TryGetValue(array[j], out List<int>? value))
					{
						value = (dictionary[array[j]] = new List<int>(2));
					}
					value.Add(array2[j]);
					continue;
				}
				array[num2] = array[j];
				array2[num2] = array2[j];
				num2++;
			}
			if (num2 < num)
			{
				Array.Resize(ref array, num2);
				Array.Resize(ref array2, num2);
			}
			_pathCollisions = dictionary;
			_pathIndices = array2;
			_pathCount = num2;
			_pathHashes = array;
		}
	}

	/// <summary>Read-only research: count distinct normalized path hashes versus the PVF opaque hash-section length.</summary>
	/// <remarks>Counts FNV64 hashes used by the independent reader; does not prove the archive's own hash scheme.</remarks>
	public (int Distinct, int Repeated, int Unhashable) CountPathHashCardinality()
	{
		var seen = new HashSet<ulong>();
		int repeated = 0, unhashable = 0;
		for (int i = 0; i < FileCount; i++)
		{
			if (!TryHashEntryPath(i, out ulong hash)) unhashable++;
			else if (!seen.Add(hash)) repeated++;
		}
		return (seen.Count, repeated, unhashable);
	}

	private bool TryHashEntryPath(int index, out ulong hash)
	{
		Span<char> destination = stackalloc char[512];
		hash = 0uL;
		PvfFileItem item = GetItem(index);
		if (!Strings.TryCopyChars(item.PathOffset, destination, out int length))
		{
			return false;
		}
		while (length > 0 && (destination[length - 1] == '/' || destination[length - 1] == '\\'))
		{
			length--;
		}
		int num = length;
		if (num + 1 >= destination.Length)
		{
			return false;
		}
		if (!Strings.TryCopyChars(item.NameOffset, destination.Slice(num + 1), out int length2))
		{
			return false;
		}
		if (length2 > 0)
		{
			if (num > 0)
			{
				destination[num] = '/';
				num += 1 + length2;
			}
			else
			{
				destination.Slice(1, length2).CopyTo(destination);
				num = length2;
			}
		}
		if (num == 0)
		{
			return false;
		}
		hash = HashNormalized(NormalizeInPlace(destination.Slice(0, num)));
		return true;
	}

	private static ReadOnlySpan<char> NormalizeInPlace(Span<char> path)
	{
		for (int i = 0; i < path.Length; i++)
		{
			char c = ((path[i] == '\\') ? '/' : path[i]);
			path[i] = char.ToLowerInvariant(c);
		}
		int j = 0;
		int num;
		for (num = path.Length; j < num && path[j] == '/'; j++)
		{
		}
		while (num > j && path[num - 1] == '/')
		{
			num--;
		}
		int num2 = j;
		return path.Slice(num2, num - num2);
	}

	private static ulong HashNormalized(ReadOnlySpan<char> path)
	{
		ulong num = 14695981039346656037uL;
		ReadOnlySpan<char> readOnlySpan = path;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			char c = readOnlySpan[i];
			num = (num ^ (byte)c) * 1099511628211L;
			num = (num ^ (byte)((int)c >> 8)) * 1099511628211L;
		}
		return num;
	}

	public PvfFileItem GetItem(int index)
	{
		if (index < 0 || index >= FileCount)
		{
			throw new ArgumentOutOfRangeException("index");
		}
		Span<byte> span = stackalloc byte[24];
		ReadGuarded(Data, _guards, _fileTableOffset + index * 24, span);
		return new PvfFileItem(
			BinaryPrimitives.ReadInt32LittleEndian(span.Slice(0, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(span.Slice(4, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(span.Slice(8, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(span.Slice(12, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(span.Slice(16, 4)),
			BinaryPrimitives.ReadInt32LittleEndian(span.Slice(20, 4)));
	}

	public string GetPath(int index)
	{
		PvfFileItem item = GetItem(index);
		return CombinePath(Strings.Resolve(item.PathOffset), Strings.Resolve(item.NameOffset));
	}

	public IEnumerable<string> EnumeratePaths()
	{
		for (int index = 0; index < FileCount; index++)
		{
			yield return GetPath(index);
		}
	}

	private static string CombinePath(string directory, string name)
	{
		if (name.Length == 0)
		{
			return directory;
		}
		if (directory.Length != 0)
		{
			return directory.TrimEnd('/', '\\') + "/" + name;
		}
		return name;
	}

	private static string NormalizePath(string path)
	{
		return path.Replace('\\', '/').Trim('/').ToLowerInvariant();
	}

	public byte[] ReadRaw(int index)
	{
		PvfFileItem item = GetItem(index);
		byte[] chunk = GetChunk(item.ChunkIndex);
		if (item.DataOffset < 0 || item.DataSize < 0 || item.DataOffset + item.DataSize > chunk.Length)
		{
			throw new PvfFormatException($"file {index} data range [{item.DataOffset}, +{item.DataSize}) is outside chunk {item.ChunkIndex} ({chunk.Length}B)");
		}
		return chunk.AsSpan(item.DataOffset, item.DataSize).ToArray();
	}

	public byte[] ReadRaw(string archivePath)
	{
		int num = FindIndex(archivePath);
		if (num < 0)
		{
			throw new FileNotFoundException("pvf file not found: " + archivePath);
		}
		return ReadRaw(num);
	}

	public string ReadText(int index)
	{
		PvfFileItem item = GetItem(index);
		byte[] array = ReadRaw(index);
		return item.DataType switch
		{
			1 => PvfScriptDecoder.Decode(array, Strings),
			3 => Encoding.Unicode.GetString(array),
			_ => string.Empty,
		};
	}

	public string ReadText(string archivePath)
	{
		int num = FindIndex(archivePath);
		if (num < 0)
		{
			throw new FileNotFoundException("pvf file not found: " + archivePath);
		}
		return ReadText(num);
	}

	public byte[] GetChunk(int index)
	{
		return GetChunk(index, MaxChunkBytes);
	}

	internal byte[] GetChunk(int index, long maxChunkBytes)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
		using (_chunkGate.EnterScope())
		{
			if (_chunks.TryGetValue(index, out byte[]? value))
			{
				return value;
			}
			byte[] array = DecodeChunk(index);
			_chunks.Add(index, array);
			_chunkOrder.Enqueue(index);
			_chunkBytes += array.Length;
			while (_chunkBytes > maxChunkBytes && _chunkOrder.Count > 0)
			{
				if (_chunkOrder.Peek() == index)
				{
					break;
				}
				int key = _chunkOrder.Dequeue();
				if (_chunks.Remove(key, out byte[]? value2))
				{
					_chunkBytes -= value2.Length;
				}
			}
			return array;
		}
	}

	/// <summary>Returns an existing encrypted chunk's exact on-disk range within the unwrapped PVF.</summary>
	public (int Offset, int Length, int OriginalSize) GetStoredChunkRange(int index)
	{
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
		if (index < 0 || index >= _groups.Length)
			throw new ArgumentOutOfRangeException(nameof(index));
		int start = index > 0 ? _groups[index - 1].CompressedEnd : 0;
		int end = _groups[index].CompressedEnd;
		if (start < 0 || end <= start || (long)_bodyOffset + end > _length)
			throw new PvfFormatException($"chunk {index} has invalid stored range");
		return (checked(_bodyOffset + start), end - start, _groups[index].OriginalSize);
	}

	public byte[] DecodeChunk(int index)
	{
		if (index < 0 || index >= _groups.Length)
		{
			throw new PvfFormatException($"chunk {index} is out of range (have {_groups.Length})");
		}
		int num = ((index > 0) ? _groups[index - 1].CompressedEnd : 0);
		int compressedEnd = _groups[index].CompressedEnd;
		int num2 = compressedEnd - num;
		if (num2 <= 0)
		{
			throw new PvfFormatException($"chunk {index} compressed range is empty ({num}..{compressedEnd})");
		}
		int num3 = _bodyOffset + num;
		if (num3 < 0 || num3 + num2 > _length)
		{
			throw new PvfFormatException($"chunk {index} exceeds the archive");
		}
		byte[] array = ReadGuarded(Data, _guards, num3, num2);
		PvfCipher.Transform(_keys.BodyChunk, array, _keys.Scheme, 2531011u);
		return Inflate(array, _groups[index].OriginalSize, $"chunk {index}");
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
		{
			return;
		}
		unsafe
		{
			if (_accessor != null)
			{
				if (_pointer != null)
				{
					_accessor.SafeMemoryMappedViewHandle.ReleasePointer();
				}
				_accessor.Dispose();
			}
			_map?.Dispose();
		}
		using (_chunkGate.EnterScope())
		{
			_chunks.Clear();
			_chunkOrder.Clear();
			_chunkBytes = 0L;
		}
		Strings?.Dispose();
	}

	private static int CheckedMultiply(int left, int right, string label)
	{
		long num = (long)left * (long)right;
		if (left < 0 || right < 0 || num > int.MaxValue)
		{
			throw new PvfFormatException($"{label} size overflows ({left} * {right})");
		}
		return (int)num;
	}

	private static int CheckedAdd(int left, int right, string label)
	{
		long num = (long)left + (long)right;
		if (right < 0 || num > int.MaxValue)
		{
			throw new PvfFormatException($"{label} offset overflows ({left} + {right})");
		}
		return (int)num;
	}

	private static unsafe PvfPoolBuffer InflatePool(byte[] compressed, int expectedSize, string label)
	{
		if (expectedSize <= 0)
		{
			return PvfPoolBuffer.Empty;
		}
		PvfPoolBuffer? mapped = expectedSize >= PvfPoolBuffer.MappedThreshold
			? PvfPoolBuffer.CreateMapped(expectedSize, label)
			: null;
		if (mapped == null)
		{
			return PvfPoolBuffer.FromArray(Inflate(compressed, expectedSize, label + " string pool"));
		}
		try
		{
			using MemoryStream stream = new MemoryStream(compressed, writable: false);
			using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
			using UnmanagedMemoryStream target = new UnmanagedMemoryStream(mapped.Pointer, expectedSize, expectedSize, FileAccess.Write);
			zLibStream.CopyTo(target);
			if (target.Position != expectedSize)
			{
				throw new PvfFormatException($"{label} string pool size mismatch: expected {expectedSize} got {target.Position}");
			}
			if (zLibStream.ReadByte() != -1)
			{
				throw new PvfFormatException($"{label} string pool size mismatch: expected {expectedSize} but the stream has more");
			}
			return mapped;
		}
		catch (InvalidDataException inner)
		{
			mapped.Dispose();
			throw new PvfFormatException(label + " string pool is not a valid zlib stream", inner);
		}
		catch
		{
			mapped.Dispose();
			throw;
		}
	}

	private static byte[] Inflate(byte[] compressed, int expectedSize, string label)
	{
		try
		{
			using MemoryStream stream = new MemoryStream(compressed, writable: false);
			using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
			if (expectedSize < 0)
			{
				using MemoryStream memoryStream = new MemoryStream(compressed.Length * 4);
				zLibStream.CopyTo(memoryStream);
				return memoryStream.ToArray();
			}
			byte[] array = new byte[expectedSize];
			int num;
			for (int i = 0; i < expectedSize; i += num)
			{
				num = zLibStream.Read(array, i, expectedSize - i);
				if (num == 0)
				{
					throw new PvfFormatException($"{label} size mismatch: expected {expectedSize} got {i}");
				}
			}
			if (zLibStream.ReadByte() != -1)
			{
				throw new PvfFormatException($"{label} size mismatch: expected {expectedSize} but the stream has more");
			}
			return array;
		}
		catch (InvalidDataException inner)
		{
			throw new PvfFormatException(label + " is not a valid zlib stream", inner);
		}
	}
}
