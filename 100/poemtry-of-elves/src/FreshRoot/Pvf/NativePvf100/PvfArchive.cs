using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Serve100.GameWorld.NativePvf100.NativePvf100;
using Serve100.GameWorld.Resources;

namespace Serve100.GameWorld.NativePvf100;

public sealed class PvfArchive : IDisposable
{
	private const uint MagicSignature = 1768975214u;

	private const int HeaderSize = 48;

	private const int FileItemSize = 24;

	private const int GroupItemSize = 8;

	private const long MaxChunkCacheBytes = 33554432L;

	private SafeFileHandle _handle;

	private long _fileLength;

	private long _sourceLastWriteUtcTicks;

	private byte[] _strA = Array.Empty<byte>();

	private byte[] _strW = Array.Empty<byte>();

	private int[] _groupEnd = Array.Empty<int>();

	private PvfEntry[] _items = Array.Empty<PvfEntry>();

	private readonly Dictionary<int, int> _pathIndex = new Dictionary<int, int>();

	private readonly Dictionary<int, List<int>> _pathCollisions = new Dictionary<int, List<int>>();

	private long _bodyOffset;

	private bool _isClient100;

	private Client100Envelope _envelope;

	private readonly object _chunkSync = new object();

	private ResourceReadCache<int, byte[]> _chunkCache = NewChunkCache();

	private bool _disposed;

	private static readonly Encoding Gb18030 = CreateGb18030();

	public int FileCount { get; private set; }

	public int GroupCount { get; private set; }

	public int HashSize { get; private set; }

	public int NameSize { get; private set; }

	public string Format { get; private set; } = "unknown";

	public string SourcePath { get; private set; } = "";

	public long BodyOffset => _bodyOffset;

	public IReadOnlyList<int> GroupEnds => (IReadOnlyList<int>)_groupEnd;

	/// <summary>第 idx 个分块解压后的明文（多个文件共用一个分块，按 DataOffset/DataSize 切分）。</summary>
	public byte[] ReadChunkPlain(int idx) => Chunk(idx);

	/// <summary>把明文分块按客户端格式（zlib + mAIn 密钥流）编回存储字节。</summary>
	public static byte[] EncodeChunkPlain(byte[] plain)
	{
		byte[] compressed = PvfDecryptor.ZlibCompress(plain);
		return DecryptProtectedCore("mAIn", compressed, 2531011u)!;
	}

	public IReadOnlyList<PvfEntry> Items => _items;

	public long ChunkCacheBytes
	{
		get
		{
			lock (_chunkSync)
			{
				return _chunkCache.Info.Size;
			}
		}
	}

	public long ChunkCacheLimitBytes => 33554432L;

	public bool IsSourceCurrent()
	{
		try
		{
			if (string.IsNullOrWhiteSpace(SourcePath) || _handle == null || _handle.IsClosed)
			{
				return false;
			}
			FileInfo fileInfo = new FileInfo(SourcePath);
			return fileInfo.Exists && fileInfo.Length == _fileLength && fileInfo.LastWriteTimeUtc.Ticks == _sourceLastWriteUtcTicks;
		}
		catch
		{
			return false;
		}
	}

	public static PvfArchive Open(string path)
	{
		PvfArchive pvfArchive = new PvfArchive();
		pvfArchive.Load(path);
		return pvfArchive;
	}

	public void Load(string path)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ResetFile();
		SourcePath = path ?? "";
		if (string.IsNullOrWhiteSpace(SourcePath))
		{
			throw new InvalidOperationException("PVF 路径为空");
		}
		FileInfo fileInfo = new FileInfo(SourcePath);
		_handle = File.OpenHandle(SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, FileOptions.RandomAccess, 0L);
		_fileLength = fileInfo.Length;
		_sourceLastWriteUtcTicks = fileInfo.LastWriteTimeUtc.Ticks;
		if (_fileLength < 48)
		{
			throw new InvalidOperationException("PVF 文件过短，头部不完整");
		}
		byte[] buf = ReadRange(0L, 48);
		byte[] array = DecryptProtectedCore("hEAd", buf, 2531011u);
		if (BinaryPrimitives.ReadUInt32LittleEndian(array) != 1768975214)
		{
			array = DecryptProtectedCore("iNfO", buf, 2531011u);
			if (BinaryPrimitives.ReadUInt32LittleEndian(array) != 1768975214)
			{
				_envelope = new Client100Envelope(SourcePath);
				array = DecryptProtectedCore("iNfO", ReadRange(0L, 48), 2531011u);
				if (BinaryPrimitives.ReadUInt32LittleEndian(array) != 1768975214)
				{
					throw new InvalidOperationException("不支持的 PVF 格式（100 NKPI 签名不匹配）");
				}
			}
			_isClient100 = true;
		}
		FileCount = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(24));
		int num = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(32));
		GroupCount = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(36));
		HashSize = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(40));
		NameSize = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(44));
		PvfArchive pvfArchive = this;
		string format;
		if (_isClient100)
		{
			format = ((_envelope == null) ? "client100_nkpi" : "client100_sk_nkpi");
		}
		else
		{
			format = "protected_nkpi";
		}
		pvfArchive.Format = format;
		if (FileCount < 0 || GroupCount < 0 || HashSize < 0 || NameSize < 0 || num < 0)
		{
			throw new InvalidOperationException("PVF 头部字段非法");
		}
		long num2 = 48L;
		checked
		{
			long num3 = unchecked((long)FileCount) * 24L;
			long num4 = num2 + num3 + HashSize;
			long nameOffset = num4;
			num4 += NameSize;
			long groupOffset = num4;
			num4 += unchecked((long)GroupCount) * 8L;
			_bodyOffset = num4;
			if (_bodyOffset > _fileLength)
			{
				throw new InvalidOperationException("PVF 目录区越界，文件可能已损坏");
			}
			BuildStringBuffers(nameOffset, NameSize);
			BuildGroups(groupOffset);
			BuildItems(num2);
		}
	}

	private byte[] ReadRange(long offset, int length)
	{
		if (_handle == null || _handle.IsInvalid || _handle.IsClosed)
		{
			throw new ObjectDisposedException("PvfArchive");
		}
		if (offset < 0 || length < 0 || offset + length > _fileLength)
		{
			throw new InvalidOperationException($"PVF 读取区间越界: offset={offset}, length={length}");
		}
		byte[] array = new byte[length];
		int num;
		for (int i = 0; i < length; i += num)
		{
			num = RandomAccess.Read(_handle, array.AsSpan(i), offset + i);
			if (num <= 0)
			{
				throw new EndOfStreamException($"PVF 读取提前结束: {offset}+{length}");
			}
		}
		_envelope?.DecodeRange(array, offset, _handle, _fileLength);
		return array;
	}

	private void BuildStringBuffers(long nameOffset, int nameSize)
	{
		if (nameSize >= 16 && nameOffset >= 0 && nameOffset + nameSize <= _fileLength)
		{
			byte[] buf = ReadRange(nameOffset, nameSize);
			int at = 8;
			_strA = ReadPString(buf, _isClient100 ? "stAs" : "StRa", _isClient100 ? 3886938090u : 2859747118u, ref at) ?? Array.Empty<byte>();
			_strW = ReadPString(buf, _isClient100 ? "stWs" : "StRw", _isClient100 ? 3101599660u : 2592272439u, ref at) ?? Array.Empty<byte>();
		}
	}

	private static byte[] ReadPString(byte[] buf, string key, uint xorConst, ref int at)
	{
		if (at + 8 > buf.Length)
		{
			return null;
		}
		int num = (int)(BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(at)) ^ xorConst);
		at += 8;
		if (num <= 0 || at + num > buf.Length)
		{
			return null;
		}
		byte[] array = new byte[num];
		Buffer.BlockCopy(buf, at, array, 0, num);
		at += num;
		byte[] data = DecryptPString(key, array);
		try
		{
			return Inflate(data);
		}
		catch
		{
			return null;
		}
	}

	private void BuildGroups(long groupOffset)
	{
		_groupEnd = new int[GroupCount];
		if (GroupCount != 0)
		{
			int length = checked(GroupCount * 8);
			byte[] buf = ReadRange(groupOffset, length);
			buf = DecryptProtectedCore(_isClient100 ? "Gidx" : "grpi", buf, 2531011u);
			for (int i = 0; i < GroupCount; i++)
			{
				_groupEnd[i] = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(i * 8));
			}
		}
	}

	private void BuildItems(long tableOffset)
	{
		_items = new PvfEntry[FileCount];
		_pathIndex.Clear();
		_pathCollisions.Clear();
		_pathIndex.EnsureCapacity(FileCount);
		int length = checked(FileCount * 24);
		byte[] array = ReadRange(tableOffset, length);
		for (int i = 0; i < FileCount; i++)
		{
			int num = i * 24;
			int nameOffset = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(num));
			int directoryOffset = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(num + 4));
			int chunk = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(num + 8));
			int dataOffset = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(num + 12));
			int dataSize = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(num + 16));
			int dataType = BinaryPrimitives.ReadInt32LittleEndian(array.AsSpan(num + 20));
			_items[i] = new PvfEntry(nameOffset, directoryOffset, chunk, dataOffset, dataSize, dataType);
			string path = GetPath(i);
			if (path.Length == 0)
			{
				continue;
			}
			int hashCode = StringComparer.OrdinalIgnoreCase.GetHashCode(path);
			if (_pathIndex.TryAdd(hashCode, i))
			{
				continue;
			}
			int idx = _pathIndex[hashCode];
			if (string.Equals(GetPath(idx), path, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			if (!_pathCollisions.TryGetValue(hashCode, out var value))
			{
				value = new List<int>(1);
				_pathCollisions[hashCode] = value;
			}
			bool flag = false;
			foreach (int item in value)
			{
				if (string.Equals(GetPath(item), path, StringComparison.OrdinalIgnoreCase))
				{
					flag = true;
					break;
				}
			}
			if (!flag)
			{
				value.Add(i);
			}
		}
	}

	public string GetPath(int idx)
	{
		if (idx < 0 || idx >= _items.Length)
		{
			return "";
		}
		PvfEntry pvfEntry = _items[idx];
		string text = ResolveString(pvfEntry.NameOffset);
		string text2 = ResolveString(pvfEntry.DirectoryOffset);
		if (!string.IsNullOrEmpty(text2))
		{
			return NormalizePath(text2 + "/" + text);
		}
		return NormalizePath(text);
	}

	public int Find(string relPath)
	{
		string text = NormalizePath(relPath);
		if (text.Length == 0)
		{
			return -1;
		}
		int hashCode = StringComparer.OrdinalIgnoreCase.GetHashCode(text);
		if (!_pathIndex.TryGetValue(hashCode, out var value))
		{
			return -1;
		}
		if (string.Equals(GetPath(value), text, StringComparison.OrdinalIgnoreCase))
		{
			return value;
		}
		if (!_pathCollisions.TryGetValue(hashCode, out var value2))
		{
			return -1;
		}
		foreach (int item in value2)
		{
			if (string.Equals(GetPath(item), text, StringComparison.OrdinalIgnoreCase))
			{
				return item;
			}
		}
		return -1;
	}

	public List<int> FindFuzzy(string keyword, int limit)
	{
		List<int> list = new List<int>();
		string text = (keyword ?? "").Trim();
		if (text.Length == 0 || limit <= 0)
		{
			return list;
		}
		for (int i = 0; i < _items.Length; i++)
		{
			if (GetPath(i).Contains(text, StringComparison.OrdinalIgnoreCase))
			{
				list.Add(i);
				if (list.Count >= limit)
				{
					break;
				}
			}
		}
		return list;
	}

	public string ResolveString(int off)
	{
		if (off < 0)
		{
			return "";
		}
		if ((off & 1) == 0)
		{
			return ReadCString(_strA, off >> 1);
		}
		return ReadUtf16(_strW, (off >> 1) * 2);
	}

	private byte[] Chunk(int idx)
	{
		ResourceReadCache<int, byte[]> chunkCache;
		lock (_chunkSync)
		{
			chunkCache = _chunkCache;
		}
		return chunkCache.Get(idx, () => ReadChunk(idx));
	}

	private static ResourceReadCache<int, byte[]> NewChunkCache()
	{
		return new ResourceReadCache<int, byte[]>(33554432L, int.MaxValue, 2, (byte[] bytes) => bytes.LongLength);
	}

	private byte[] ReadChunk(int idx)
	{
		if (idx < 0 || idx >= _groupEnd.Length)
		{
			throw new InvalidOperationException("PVF chunk 下标越界: " + idx);
		}
		int num = ((idx > 0) ? _groupEnd[idx - 1] : 0);
		int num2 = _groupEnd[idx];
		if (num2 <= num)
		{
			throw new InvalidOperationException("PVF chunk 区间非法: " + idx);
		}
		int num3 = num2 - num;
		long num4 = _bodyOffset + num;
		if (num4 < 0 || num4 + num3 > _fileLength)
		{
			throw new InvalidOperationException("PVF chunk 数据越界: " + idx);
		}
		byte[] buf = ReadRange(num4, num3);
		buf = DecryptProtectedCore(_isClient100 ? "mAIn" : "bODy", buf, 2531011u);
		return Inflate(buf);
	}

	public byte[] ReadRaw(int idx)
	{
		PvfEntry pvfEntry = _items[idx];
		byte[] array = Chunk(pvfEntry.Chunk);
		if (pvfEntry.DataOffset < 0 || pvfEntry.DataSize < 0 || (long)pvfEntry.DataOffset + (long)pvfEntry.DataSize > array.Length)
		{
			throw new InvalidDataException("PVF file data range outside decoded chunk: " + idx);
		}
		byte[] array2 = new byte[pvfEntry.DataSize];
		Buffer.BlockCopy(array, pvfEntry.DataOffset, array2, 0, pvfEntry.DataSize);
		return array2;
	}

	public Dictionary<int, byte[]> ReadRawBatch(IEnumerable<int> indexes)
	{
		Dictionary<int, List<int>> dictionary = new Dictionary<int, List<int>>();
		foreach (int index in indexes)
		{
			if (index >= 0 && index < _items.Length)
			{
				int chunk = _items[index].Chunk;
				if (!dictionary.TryGetValue(chunk, out var value))
				{
					value = (dictionary[chunk] = new List<int>());
				}
				value.Add(index);
			}
		}
		Dictionary<int, byte[]> dictionary2 = new Dictionary<int, byte[]>();
		foreach (KeyValuePair<int, List<int>> item in dictionary)
		{
			byte[] array;
			try
			{
				array = Chunk(item.Key);
			}
			catch
			{
				continue;
			}
			foreach (int item2 in item.Value)
			{
				PvfEntry pvfEntry = _items[item2];
				if (pvfEntry.DataOffset >= 0 && pvfEntry.DataSize >= 0 && pvfEntry.DataOffset + pvfEntry.DataSize <= array.Length)
				{
					byte[] array2 = new byte[pvfEntry.DataSize];
					Buffer.BlockCopy(array, pvfEntry.DataOffset, array2, 0, pvfEntry.DataSize);
					dictionary2[item2] = array2;
				}
			}
		}
		return dictionary2;
	}

	public string ReadText(int idx)
	{
		PvfEntry pvfEntry = _items[idx];
		return DecodeText(ReadRaw(idx), pvfEntry.DataType);
	}

	public string DecodeText(byte[] raw, int dataType)
	{
		if (raw == null || raw.Length == 0)
		{
			return "";
		}
		return dataType switch
		{
			1 => DecodeScript(raw, ResolveDisplayString, _isClient100), 
			3 => Encoding.Unicode.GetString(raw), 
			_ => DecodeByteText(raw), 
		};
	}

	public string DecodeScript(byte[] raw)
	{
		return DecodeScript(raw, ResolveDisplayString, _isClient100);
	}

	private string ResolveDisplayString(int offset)
	{
		string text = ResolveString(offset);
		if (!_isClient100 || !text.StartsWith('<'))
		{
			return text;
		}
		return LocalizedStrings.Resolve(this, text);
	}

	public static string DecodeScript(byte[] raw, Func<int, string> resolveString)
	{
		return DecodeScript(raw, resolveString, client100: false);
	}

	private static string DecodeScript(byte[] raw, Func<int, string> resolveString, bool client100)
	{
		if (raw.Length % 5 != 0)
		{
			throw new InvalidDataException("PVF script ends in a partial token");
		}
		StringBuilder stringBuilder = new StringBuilder(raw.Length);
		int num = raw.Length / 5;
		for (int i = 0; i < num; i++)
		{
			int num2 = i * 5;
			byte b = raw[num2];
			int num3 = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(num2 + 1));
			switch (b)
			{
			case 0:
				stringBuilder.Append(num3.ToString(CultureInfo.InvariantCulture)).Append(' ');
				break;
			case 2:
				stringBuilder.Append(BitConverter.Int32BitsToSingle(num3).ToString(client100 ? "R" : "0.00", CultureInfo.InvariantCulture)).Append(' ');
				break;
			case 3:
				stringBuilder.Append('\n').Append(resolveString(num3)).Append('\n');
				break;
			case 5:
				stringBuilder.Append("\n{5=``}");
				break;
			case 6:
				stringBuilder.Append('`').Append(resolveString(num3)).Append("` ");
				break;
			case 7:
				stringBuilder.Append("\n{7=``}");
				break;
			case 8:
				if (client100)
				{
					stringBuilder.Append('`').Append(resolveString(num3)).Append("` ");
				}
				break;
			case 9:
			{
				if (i + 1 >= num || raw[num2 + 5] != 9)
				{
					throw new InvalidDataException("PVF int64 token is missing its low word");
				}
				uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(num2 + 6));
				stringBuilder.Append(((long)(((ulong)(uint)num3 << 32) | num4)).ToString(CultureInfo.InvariantCulture)).Append(' ');
				i++;
				break;
			}
			}
		}
		return stringBuilder.ToString();
	}

	public static byte[] DecryptProtectedCore(string key, byte[] buf, uint magic)
	{
		if ((magic == 2531011 || magic == 2531017) ? true : false)
		{
			if (buf == null)
			{
				return null;
			}
			byte[] array = (byte[])buf.Clone();
			if (magic == 2531011)
			{
				PvfDecryptor.DecryptProtected(key, array);
			}
			else
			{
				PvfDecryptor.DecryptPString(key, array);
			}
			return array;
		}
		if (string.IsNullOrEmpty(key) || buf == null || buf.Length < 4 || key.Length < 4)
		{
			return buf;
		}
		byte[] array2 = new byte[buf.Length];
		Buffer.BlockCopy(buf, 0, array2, 0, buf.Length);
		uint num = key[0];
		uint num2 = key[1];
		uint num3 = key[2];
		uint num4 = key[3];
		uint num5 = 866031377 * num + 915 * (num4 + 915 * (num3 + 915 * num2));
		int num6 = array2.Length;
		int num7 = num6 >> 2;
		int num8 = num6 - (num7 << 2);
		for (int i = 0; i < num7; i++)
		{
			uint num9 = 214013 * num5 + magic;
			num5 = 214013 * num9 + magic;
			uint num10 = (num9 & 0xFFFF0000u) + (num5 >> 16);
			int start = i << 2;
			uint value = BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(start)) ^ num10;
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(start), value);
		}
		if (num8 > 0)
		{
			uint num11 = 214013 * num5 + magic;
			uint num12 = 214013 * num11 + magic;
			uint value2 = (num11 & 0xFFFF0000u) + (num12 >> 16);
			byte[] array3 = new byte[4];
			BinaryPrimitives.WriteUInt32LittleEndian(array3, value2);
			int num13 = num6 - num8;
			for (int j = 0; j < num8; j++)
			{
				array2[num13 + j] ^= array3[j];
			}
		}
		return array2;
	}

	public static byte[] DecryptPString(string key, byte[] buf)
	{
		return DecryptProtectedCore(key, buf, 2531017u);
	}

	private static byte[] Inflate(byte[] data)
	{
		using MemoryStream stream = new MemoryStream(data, writable: false);
		using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
		using MemoryStream memoryStream = new MemoryStream();
		zLibStream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}

	private static string ReadCString(byte[] buf, int start)
	{
		if (buf == null || start < 0 || start >= buf.Length)
		{
			return "";
		}
		int num = Array.IndexOf(buf, (byte)0, start);
		if (num < 0)
		{
			return "";
		}
		return DecodeByteText(buf.AsSpan(start, num - start));
	}

	private static string ReadUtf16(byte[] buf, int start)
	{
		if (buf == null || start < 0 || start >= buf.Length)
		{
			return "";
		}
		int i;
		for (i = start; i + 1 < buf.Length && (buf[i] != 0 || buf[i + 1] != 0); i += 2)
		{
		}
		if (i <= start)
		{
			return "";
		}
		return Encoding.Unicode.GetString(buf, start, i - start);
	}

	private static Encoding CreateGb18030()
	{
		try
		{
			Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
			return Encoding.GetEncoding("gb18030");
		}
		catch
		{
			return null;
		}
	}

	public static string DecodeByteText(ReadOnlySpan<byte> raw)
	{
		if (raw.Length == 0)
		{
			return "";
		}
		try
		{
			return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(raw);
		}
		catch
		{
		}
		if (Gb18030 != null)
		{
			try
			{
				return Gb18030.GetString(raw);
			}
			catch
			{
			}
		}
		return Encoding.Latin1.GetString(raw);
	}

	public static string DecodeByteText(byte[] raw)
	{
		if (raw != null)
		{
			return DecodeByteText(raw.AsSpan());
		}
		return "";
	}

	public static string NormalizePath(string value)
	{
		value = (value ?? "").Replace('\\', '/').Trim();
		while (value.StartsWith("./") || value.StartsWith("/"))
		{
			string text2;
			if (!value.StartsWith("./"))
			{
				string text = value;
				text2 = text.Substring(1, text.Length - 1);
			}
			else
			{
				string text = value;
				text2 = text.Substring(2, text.Length - 2);
			}
			value = text2;
		}
		if (value.Length == 0)
		{
			return "";
		}
		List<string> list = new List<string>();
		string[] array = value.Split('/');
		foreach (string text3 in array)
		{
			if (text3.Length == 0 || text3 == ".")
			{
				continue;
			}
			if (text3 == "..")
			{
				if (list.Count > 0)
				{
					list.RemoveAt(list.Count - 1);
				}
			}
			else
			{
				list.Add(text3);
			}
		}
		return string.Join('/', list);
	}

	public static string PathKey(string value)
	{
		return NormalizePath(value).ToLowerInvariant();
	}

	private void ResetFile()
	{
		lock (_chunkSync)
		{
			_chunkCache.Dispose();
			if (!_disposed)
			{
				_chunkCache = NewChunkCache();
			}
			_pathIndex.Clear();
			_pathCollisions.Clear();
			_items = Array.Empty<PvfEntry>();
			_groupEnd = Array.Empty<int>();
			_strA = Array.Empty<byte>();
			_strW = Array.Empty<byte>();
			_bodyOffset = 0L;
			_isClient100 = false;
			_envelope = null;
			FileCount = 0;
			GroupCount = 0;
			HashSize = 0;
			NameSize = 0;
			Format = "unknown";
			if (_handle != null)
			{
				try
				{
					_handle.Dispose();
				}
				catch
				{
				}
				_handle = null;
			}
			_fileLength = 0L;
			_sourceLastWriteUtcTicks = 0L;
		}
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			_disposed = true;
			ResetFile();
			GC.SuppressFinalize(this);
		}
	}
}
