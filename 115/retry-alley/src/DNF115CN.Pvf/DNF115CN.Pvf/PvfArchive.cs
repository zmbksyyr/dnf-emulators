using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace DNF115CN.Pvf;

public sealed class PvfArchive
{
	private readonly byte[] _data;

	private readonly PvfSectionKeys _keys;

	private readonly PvfGroupItem[] _groups;

	private readonly Dictionary<int, byte[]> _chunks = new Dictionary<int, byte[]>();

	private readonly Lock _chunkGate = new Lock();

	private readonly int _fileTableOffset;

	private readonly int _bodyOffset;

	private readonly Lock _indexGate = new Lock();

	private Dictionary<ulong, int>? _pathIndex;

	private Dictionary<ulong, List<int>>? _pathCollisions;

	public PvfArchiveFormat Format { get; }

	public PvfHeader Header { get; }

	public PvfStringPool Strings { get; }

	public int FileCount => Header.FileCount;

	public int ChunkCount => _groups.Length;

	public int BodyOffset => _bodyOffset;

	private PvfArchive(byte[] data, PvfArchiveFormat format, PvfHeader header, PvfStringPool strings, PvfGroupItem[] groups, int fileTableOffset, int bodyOffset)
	{
		_data = data;
		Format = format;
		Header = header;
		Strings = strings;
		_groups = groups;
		_fileTableOffset = fileTableOffset;
		_bodyOffset = bodyOffset;
		_keys = PvfLayout.KeysFor(format);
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
		string path = (string.IsNullOrWhiteSpace(sealedKeyPath) ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(archivePath)) ?? ".", "sk.dat") : sealedKeyPath);
		Pvf115KeyMaterial keys;
		return OpenClient115Bytes(File.ReadAllBytes(archivePath), File.ReadAllBytes(executablePath), File.ReadAllBytes(path), out keys);
	}

	public static PvfArchive OpenClient115Bytes(byte[] archive, ReadOnlySpan<byte> executable, ReadOnlySpan<byte> sealedKeys, out Pvf115KeyMaterial keys)
	{
		keys = Pvf115Container.Unprotect(archive, executable, sealedKeys);
		if (!TryOpen(archive, PvfArchiveFormat.Paged115, out PvfArchive archive2, out string reason))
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
			if (TryOpen(data, pvfArchiveFormat, out PvfArchive archive, out string reason))
			{
				return archive;
			}
			list.Add($"{pvfArchiveFormat}: {reason}");
		}
		throw new PvfFormatException("pvf archive matches no known format — " + string.Join("; ", list));
	}

	public static bool TryOpen(byte[] data, PvfArchiveFormat format, out PvfArchive? archive, out string reason)
	{
		archive = null;
		PvfSectionKeys pvfSectionKeys = PvfLayout.KeysFor(format);
		byte[] array = data.AsSpan(0, 48).ToArray();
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
			archive = Build(data, format, pvfSectionKeys, header);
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
		return new PvfHeader(BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(24, 4)), BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(32, 4)), BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(36, 4)), BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(40, 4)), BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(44, 4)));
	}

	private static PvfArchive Build(byte[] data, PvfArchiveFormat format, PvfSectionKeys keys, PvfHeader header)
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
		PvfStringPool strings = ReadStringPools(data.AsSpan(start2, header.NameSize), keys);
		PvfGroupItem[] groups = ReadGroups(data.AsSpan(start, num), keys, header.GroupCount);
		return new PvfArchive(data, format, header, strings, groups, fileTableOffset, num2);
	}

	private static PvfStringPool ReadStringPools(ReadOnlySpan<byte> nameBlock, PvfSectionKeys keys)
	{
		if (nameBlock.Length < 16)
		{
			return new PvfStringPool(Array.Empty<byte>(), Array.Empty<byte>());
		}
		int cursor = 8;
		byte[] ansi = ReadPool(nameBlock, ref cursor, keys, keys.AnsiPool, keys.AnsiPoolSizeMask, "ansi");
		byte[] unicode = ReadPool(nameBlock, ref cursor, keys, keys.UnicodePool, keys.UnicodePoolSizeMask, "unicode");
		return new PvfStringPool(ansi, unicode);
	}

	private static byte[] ReadPool(ReadOnlySpan<byte> nameBlock, ref int cursor, PvfSectionKeys keys, string key, uint sizeMask, string label)
	{
		if (cursor + 8 > nameBlock.Length)
		{
			return Array.Empty<byte>();
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(nameBlock.Slice(cursor, 4));
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(nameBlock.Slice(cursor + 4, 4));
		cursor += 8;
		int num3 = (int)(num ^ sizeMask);
		if (num3 <= 0 || cursor + num3 > nameBlock.Length)
		{
			throw new PvfFormatException($"{label} string pool has an invalid compressed size {num3}");
		}
		byte[] array = nameBlock.Slice(cursor, num3).ToArray();
		cursor += num3;
		PvfCipher.Transform(key, array, keys.Scheme, 2531017u);
		int expectedSize = (int)num2 ^ num3;
		return Inflate(array, expectedSize, label + " string pool");
	}

	private static PvfGroupItem[] ReadGroups(ReadOnlySpan<byte> section, PvfSectionKeys keys, int count)
	{
		byte[] array = section.ToArray();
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
		string text = NormalizePath(archivePath);
		if (text.Length == 0)
		{
			return -1;
		}
		Dictionary<ulong, int> dictionary = EnsurePathIndex();
		ulong key = HashNormalized(text.AsSpan());
		if (!dictionary.TryGetValue(key, out var value))
		{
			return -1;
		}
		if (Matches(value, text))
		{
			return value;
		}
		if (_pathCollisions != null && _pathCollisions.TryGetValue(key, out List<int> value2))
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

	private bool Matches(int index, string normalizedPath)
	{
		return string.Equals(NormalizePath(GetPath(index)), normalizedPath, StringComparison.Ordinal);
	}

	private Dictionary<ulong, int> EnsurePathIndex()
	{
		if (_pathIndex != null)
		{
			return _pathIndex;
		}
		using (_indexGate.EnterScope())
		{
			if (_pathIndex != null)
			{
				return _pathIndex;
			}
			Dictionary<ulong, int> dictionary = new Dictionary<ulong, int>(FileCount);
			Dictionary<ulong, List<int>> dictionary2 = null;
			for (int i = 0; i < FileCount; i++)
			{
				if (TryHashEntryPath(i, out var hash) && !dictionary.TryAdd(hash, i))
				{
					if (dictionary2 == null)
					{
						dictionary2 = new Dictionary<ulong, List<int>>();
					}
					if (!dictionary2.TryGetValue(hash, out var value))
					{
						value = (dictionary2[hash] = new List<int>());
					}
					value.Add(i);
				}
			}
			_pathCollisions = dictionary2;
			_pathIndex = dictionary;
			return dictionary;
		}
	}

	private bool TryHashEntryPath(int index, out ulong hash)
	{
		Span<char> destination = stackalloc char[512];
		hash = 0uL;
		PvfFileItem item = GetItem(index);
		if (!Strings.TryCopyChars(item.PathOffset, destination, out var length))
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
		if (!Strings.TryCopyChars(item.NameOffset, destination.Slice(num + 1), out var length2))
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
		Span<byte> span = _data.AsSpan(_fileTableOffset + index * 24, 24);
		return new PvfFileItem(BinaryPrimitives.ReadInt32LittleEndian(span.Slice(0, 4)), BinaryPrimitives.ReadInt32LittleEndian(span.Slice(4, 4)), BinaryPrimitives.ReadInt32LittleEndian(span.Slice(8, 4)), BinaryPrimitives.ReadInt32LittleEndian(span.Slice(12, 4)), BinaryPrimitives.ReadInt32LittleEndian(span.Slice(16, 4)), BinaryPrimitives.ReadInt32LittleEndian(span.Slice(20, 4)));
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
			return directory.TrimEnd(new char[2] { '/', '\\' }) + "/" + name;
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
		using (_chunkGate.EnterScope())
		{
			if (_chunks.TryGetValue(index, out byte[] value))
			{
				return value;
			}
			byte[] array = DecodeChunk(index);
			_chunks.Add(index, array);
			return array;
		}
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
		if (num3 < 0 || num3 + num2 > _data.Length)
		{
			throw new PvfFormatException($"chunk {index} exceeds the archive");
		}
		byte[] array = _data.AsSpan(num3, num2).ToArray();
		PvfCipher.Transform(_keys.BodyChunk, array, _keys.Scheme, 2531011u);
		return Inflate(array, _groups[index].OriginalSize, $"chunk {index}");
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

	private static byte[] Inflate(byte[] compressed, int expectedSize, string label)
	{
		try
		{
			using MemoryStream stream = new MemoryStream(compressed, writable: false);
			using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
			if (expectedSize < 0)
			{
				using (MemoryStream memoryStream = new MemoryStream(compressed.Length * 4))
				{
					zLibStream.CopyTo(memoryStream);
					return memoryStream.ToArray();
				}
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
