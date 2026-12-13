using System;

using System.Collections.Concurrent;

using System.Collections.Generic;

using System.Globalization;

using System.IO;

using System.Runtime.CompilerServices;

using System.Runtime.InteropServices;

using System.Text;



namespace PvfLib;



public sealed class PvfArchive : IDisposable

{

	private struct Type1Token(byte type, int value)

	{

		public readonly byte Type = type;



		public readonly int Value = value;

	}



	private const uint MagicSignature = 1768975214u;



	private byte[] _strABuffer;



	private byte[] _strWBuffer;



	private byte[] _bodyBuffer;



	private int _bodyOffset;



	private int _bodyLength;



	private readonly List<PvfFileData> _files = new List<PvfFileData>();



	private readonly List<GrpiItem> _groups = new List<GrpiItem>();



	private readonly Dictionary<string, int> _pathIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);



	private Dictionary<string, int> _strAOffsetCache;



	private Dictionary<string, int> _strWOffsetCache;



	private PvfHashTable _hashTable;



	private bool _disposed;



	private PvfArchiveProfile _profile;



	private PvfHeader _header;



	private byte[] _rawTableBytes;



	private int _rawTableOffset;



	private int _rawTableSize;



	private byte[] _rawHashBytes;



	private byte[] _rawNameBytes;



	private byte[] _rawGrpiBytes;



	private readonly Dictionary<int, byte[]> _overlay = new Dictionary<int, byte[]>();



	private readonly ConcurrentDictionary<int, byte[]> _chunkCache = new ConcurrentDictionary<int, byte[]>();



	public IReadOnlyList<PvfFileData> Files => _files;



	public int FileCount => _files.Count;



	public PvfHashTable HashTable => _hashTable;



	public PvfArchiveProfile Profile => _profile;



	public bool IsReadOnly => _profile == PvfArchiveProfile.Cn20210930;



	internal IReadOnlyList<GrpiItem> Groups => _groups;



	public bool HasModifications => _overlay.Count > 0;



	public int ModifiedCount => _overlay.Count;



	public PvfHeader GetHeader()

	{

		return _header;

	}



	public byte[] GetRawHashBytes()

	{

		return (byte[])_rawHashBytes.Clone();

	}



	public byte[] GetRawNameBytes()

	{

		return (byte[])_rawNameBytes.Clone();

	}



	private byte[] A()

	{

		if (_rawTableBytes == null)

		{

			_rawTableBytes = _bodyBuffer.Slice(_rawTableOffset, _rawTableSize);

		}

		return (byte[])_rawTableBytes.Clone();

	}



	private PvfArchive()

	{

	}



	public byte[] ToBytes()

	{

		a();

		byte[] array = A();

		byte[] array2 = (byte[])_rawNameBytes.Clone();

		byte[] array3 = (byte[])_rawHashBytes.Clone();

		PvfDecryptor.Decrypt("HASH", array3);

		byte[] array4 = (byte[])_rawGrpiBytes.Clone();

		PvfDecryptor.Decrypt("GRPI", array4);

		byte[] array5 = A(_header);

		PvfDecryptor.Decrypt("HeaD", array5);

		byte[] array6 = new byte[48 + array.Length + array3.Length + array2.Length + array4.Length + _bodyLength];

		int num = 0;

		Array.Copy(array5, 0, array6, num, 48);

		num += 48;

		Array.Copy(array, 0, array6, num, array.Length);

		num += array.Length;

		Array.Copy(array3, 0, array6, num, array3.Length);

		num += array3.Length;

		Array.Copy(array2, 0, array6, num, array2.Length);

		num += array2.Length;

		Array.Copy(array4, 0, array6, num, array4.Length);

		num += array4.Length;

		Buffer.BlockCopy(_bodyBuffer, _bodyOffset, array6, num, _bodyLength);

		return array6;

	}



	private static byte[] A<A>(A P_0) where A : struct

	{

		byte[] array = new byte[Marshal.SizeOf<A>()];

		GCHandle gCHandle = GCHandle.Alloc(array, GCHandleType.Pinned);

		try

		{

			Marshal.StructureToPtr(P_0, gCHandle.AddrOfPinnedObject(), fDeleteOld: false);

			return array;

		}

		finally

		{

			gCHandle.Free();

		}

	}



	public static PvfArchive Open(string filePath)

	{

		if (!File.Exists(filePath))

		{

			throw new FileNotFoundException("PVF 文件不存在", filePath);

		}

		return Open(File.ReadAllBytes(filePath));

	}



	public static PvfArchive Open(string filePath, PvfArchiveProfile profile, string clientExePath = null)

	{

		switch (profile)

		{

		case PvfArchiveProfile.Legacy86:

			return Open(filePath);

		default:

			throw new ArgumentOutOfRangeException("profile");

		case PvfArchiveProfile.Cn20210930:

			if (!File.Exists(filePath))

			{

				throw new FileNotFoundException("PVF 文件不存在", filePath);

			}

			return OpenCore(PvfCn20210930Codec.A(filePath, clientExePath), profile);

		}

	}



	public static PvfArchive Open(byte[] data)

	{

		return OpenCore(data, PvfArchiveProfile.Legacy86);

	}



	/// <summary>

	/// 用密钥档案（Client100Profile.json 的 rsaPem + masterKey）打开 Cn20210930 PVF。

	/// 这样即使客户端 DNF.exe 不是官方 34.0.44.3 构建（私服客户端），服务端也能读到同一份 Script.pvf。

	/// </summary>

	public static PvfArchive OpenWithKeyProfile(string filePath, string rsaPem, string masterKeyHex, string keyFilePath = null)

	{

		if (!File.Exists(filePath))

		{

			throw new FileNotFoundException("找不到 PVF 文件。", filePath);

		}

		return OpenCore(PvfCn20210930Codec.DecodeWithKeyProfile(filePath, keyFilePath, rsaPem, masterKeyHex), PvfArchiveProfile.Cn20210930);

	}



	private static PvfArchive OpenCore(byte[] data, PvfArchiveProfile profile)

	{

		if (data == null || data.Length < 48)

		{

			throw new InvalidDataException("数据不足以包含 PVF 头部");

		}

		PvfArchive pvfArchive = new PvfArchive

		{

			_profile = profile

		};

		try

		{

			pvfArchive.Parse(data);

			return pvfArchive;

		}

		catch

		{

			pvfArchive.Dispose();

			throw;

		}

	}



	private void a()

	{

		if (IsReadOnly)

		{

			throw new NotSupportedException("CN 34.0.44.3 PVF is read-only; mutation and repacking are not supported.");

		}

	}



	public string GetFileContent(PvfFileData file)

	{

		if (file == null)

		{

			return string.Empty;

		}

		int num = ((file.Index >= 0) ? file.Index : _files.IndexOf(file));

		if (num >= 0 && _overlay.TryGetValue(num, out var value))

		{

			return a(file.Entry.DataType, value);

		}

		return A(file.Entry);

	}



	public string GetFileContent(int fileIndex)

	{

		if (fileIndex < 0 || fileIndex >= _files.Count)

		{

			return string.Empty;

		}

		if (_overlay.TryGetValue(fileIndex, out var value))

		{

			return a(_files[fileIndex].Entry.DataType, value);

		}

		return A(_files[fileIndex].Entry);

	}



	public int FindFileIndex(string relativePath)

	{

		if (string.IsNullOrWhiteSpace(relativePath))

		{

			return -1;

		}

		string key = A(relativePath);

		if (!_pathIndex.TryGetValue(key, out var value))

		{

			return -1;

		}

		return value;

	}



	public string GetFileContent(string relativePath)

	{

		int num = FindFileIndex(relativePath);

		if (num < 0)

		{

			return string.Empty;

		}

		return GetFileContent(num);

	}



	public IReadOnlyList<PvfScriptToken> ReadScriptTokens(string relativePath)

	{

		int num = FindFileIndex(relativePath);

		if (num < 0)

		{

			throw new FileNotFoundException("PVF script entry does not exist.", relativePath);

		}

		if (_files[num].Entry.DataType != 1)

		{

			throw new InvalidDataException("PVF entry is not a five-byte token script.");

		}

		byte[] fileRawData = GetFileRawData(num);

		if (fileRawData == null || fileRawData.Length % 5 != 0)

		{

			throw new InvalidDataException("PVF script token data is missing or truncated.");

		}

		List<PvfScriptToken> list = new List<PvfScriptToken>(fileRawData.Length / 5);

		for (int i = 0; i < fileRawData.Length; i += 5)

		{

			byte b = fileRawData[i];

			int num2 = BitConverter.ToInt32(fileRawData, i + 1);

			string stringValue = null;

			if (b == 3 || b == 5 || b == 6 || b == 7 || b == 8 || (Profile == PvfArchiveProfile.Cn20210930 && b == 10))

			{

				if (IsReadOnly && num2 < 0)

				{

					DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(46, 1);

					defaultInterpolatedStringHandler.AppendLiteral("PVF string token at ");

					defaultInterpolatedStringHandler.AppendFormatted(i);

					defaultInterpolatedStringHandler.AppendLiteral(" has a negative reference.");

					throw new InvalidDataException(defaultInterpolatedStringHandler.ToStringAndClear());

				}

				stringValue = ResolveString(num2);

			}

			list.Add(new PvfScriptToken(i, b, num2, stringValue));

		}

		return list.AsReadOnly();

	}



	public byte[] GetFileRawData(int fileIndex)

	{

		if (fileIndex < 0 || fileIndex >= _files.Count)

		{

			return null;

		}

		return GetFileRawData(_files[fileIndex]);

	}



	public void SetFileRawData(string relativePath, byte[] newData, int dataType = 1)

	{

		a();

		int num = FindFileIndex(relativePath);

		if (num >= 0)

		{

			SetFileRawData(num, newData);

		}

		else

		{

			AddFileRawData(relativePath, newData, dataType);

		}

	}



	public void SetFileContent(string relativePath, string text, int dataType = 1)

	{

		a();

		int num = FindFileIndex(relativePath);

		if (num >= 0)

		{

			SetFileContent(num, text);

		}

		else

		{

			AddFileContent(relativePath, text, dataType);

		}

	}



	public int AddFileRawData(string relativePath, byte[] data, int dataType = 1)

	{

		a();

		if (string.IsNullOrWhiteSpace(relativePath))

		{

			throw new ArgumentException("PVF relative path cannot be empty.", "relativePath");

		}

		string text = A(relativePath);

		int num = FindFileIndex(text);

		if (num >= 0)

		{

			SetFileRawData(num, data);

			return num;

		}

		A(text, out var text2, out var text3);

		int nameOffset = A(text3, false);

		int pathOffset = A(text2 ?? string.Empty, false);

		PvfFileItem entry = new PvfFileItem

		{

			NameOffset = nameOffset,

			PathOffset = pathOffset,

			ChunkIndex = -1,

			DataOffset = 0,

			DataSize = (data?.Length ?? 0),

			DataType = dataType

		};

		int count = _files.Count;

		PvfFileData item = new PvfFileData

		{

			Name = text3,

			Path = (text2 ?? string.Empty),

			Entry = entry,

			Index = count

		};

		_files.Add(item);

		_pathIndex[text] = count;

		_overlay[count] = ((data != null) ? ((byte[])data.Clone()) : Array.Empty<byte>());

		_header.FileCount = _files.Count;

		return count;

	}



	public int AddFileContent(string relativePath, string text, int dataType = 1)

	{

		a();

		byte[] data = A(dataType, text);

		return AddFileRawData(relativePath, data, dataType);

	}



	public byte[] GetFileRawData(PvfFileData file)

	{

		if (file == null)

		{

			return null;

		}

		int num = ((file.Index >= 0) ? file.Index : _files.IndexOf(file));

		if (num >= 0 && _overlay.TryGetValue(num, out var value))

		{

			return (byte[])value.Clone();

		}

		PvfFileItem entry = file.Entry;

		if (IsReadOnly && entry.DataSize == 0)

		{

			return Array.Empty<byte>();

		}

		byte[] chunkData = GetChunkData(entry.ChunkIndex);

		if (chunkData == null || entry.DataOffset < 0 || entry.DataSize <= 0 || entry.DataOffset + entry.DataSize > chunkData.Length)

		{

			return null;

		}

		return chunkData.Slice(entry.DataOffset, entry.DataSize);

	}



	public void SetFileRawData(int fileIndex, byte[] newData)

	{

		a();

		if (fileIndex < 0 || fileIndex >= _files.Count)

		{

			throw new ArgumentOutOfRangeException("fileIndex");

		}

		if (newData == null)

		{

			newData = Array.Empty<byte>();

		}

		_overlay[fileIndex] = newData;

	}



	public void SetFileContent(int fileIndex, string text)

	{

		a();

		if (fileIndex < 0 || fileIndex >= _files.Count)

		{

			throw new ArgumentOutOfRangeException("fileIndex");

		}

		byte[] value = A(_files[fileIndex].Entry.DataType, text);

		_overlay[fileIndex] = value;

	}



	public bool IsFileModified(int fileIndex)

	{

		return _overlay.ContainsKey(fileIndex);

	}



	public void RevertFile(int fileIndex)

	{

		a();

		_overlay.Remove(fileIndex);

	}



	public void RevertAll()

	{

		a();

		_overlay.Clear();

	}



	public int IndexOf(PvfFileData file)

	{

		if (file == null)

		{

			return -1;

		}

		if (file.Index < 0)

		{

			return _files.IndexOf(file);

		}

		return file.Index;

	}



	public byte[] GetChunkData(int chunkIndex)

	{

		if (chunkIndex < 0 || chunkIndex >= _groups.Count)

		{

			return null;

		}

		return _chunkCache.GetOrAdd(chunkIndex, (int P_0) =>

		{

			GrpiItem grpiItem = ((P_0 > 0) ? _groups[P_0 - 1] : default(GrpiItem));

			GrpiItem grpiItem2 = _groups[P_0];

			int num = _bodyOffset + grpiItem.CompressedSize;

			int num2 = grpiItem2.CompressedSize - grpiItem.CompressedSize;

			if (num2 <= 0 || num + num2 > _bodyOffset + _bodyLength)

			{

				return (byte[])null;

			}

			byte[] array = new byte[num2];

			Buffer.BlockCopy(_bodyBuffer, num, array, 0, num2);

			if (IsReadOnly)

			{

				PvfCn20210930Codec.Decrypt("mAIn", array);

				return PvfDecryptor.ZlibDecompress(array, grpiItem2.OriginalSize);

			}

			PvfDecryptor.Decrypt("BodY", array);

			return PvfDecryptor.ZlibDecompress(array);

		});

	}



	public byte[] GetChunkRawEncrypted(int chunkIndex)

	{

		if (chunkIndex < 0 || chunkIndex >= _groups.Count)

		{

			return null;

		}

		GrpiItem grpiItem = ((chunkIndex > 0) ? _groups[chunkIndex - 1] : default(GrpiItem));

		GrpiItem grpiItem2 = _groups[chunkIndex];

		int num = _bodyOffset + grpiItem.CompressedSize;

		int num2 = grpiItem2.CompressedSize - grpiItem.CompressedSize;

		if (num2 <= 0 || num + num2 > _bodyOffset + _bodyLength)

		{

			return null;

		}

		byte[] array = new byte[num2];

		Buffer.BlockCopy(_bodyBuffer, num, array, 0, num2);

		return array;

	}



	private void Parse(byte[] allBytes)

	{

		byte[] array = allBytes.Slice(0, 48);

		if (IsReadOnly)

		{

			PvfCn20210930Codec.Decrypt("iNfO", array);

		}

		else if (PvfDecryptor.Decrypt("HeaD", array) != 0)

		{

			throw new InvalidDataException("PVF 头部解密失败");

		}

		PvfHeader pvfHeader = array.ToStruct<PvfHeader>();

		if (pvfHeader.Signature != 1768975214)

		{

			throw new InvalidDataException("无效的 PVF 签名");

		}

		A(pvfHeader, allBytes.Length);

		if (IsReadOnly)

		{

			ValidateTargetHeader(pvfHeader, allBytes.Length);

		}

		_header = pvfHeader;

		int num = 48;

		int num2 = num;

		int num3 = pvfHeader.FileCount * 24;

		num += num3;

		int offset = num;

		num += pvfHeader.HashTableSize;

		int offset2 = num;

		num += pvfHeader.NameTableSize;

		int offset3 = num;

		int num4 = pvfHeader.GroupCount * 8;

		num += num4;

		_bodyBuffer = allBytes;

		_bodyOffset = num;

		_bodyLength = pvfHeader.BodySize;

		_rawTableOffset = num2;

		_rawTableSize = num3;

		byte[] array2 = allBytes.Slice(offset, pvfHeader.HashTableSize);

		byte[] array3 = allBytes.Slice(offset2, pvfHeader.NameTableSize);

		byte[] array4 = allBytes.Slice(offset3, num4);

		_rawNameBytes = (byte[])array3.Clone();

		if (IsReadOnly)

		{

			PvfCn20210930Codec.Decrypt("Gidx", array4);

			PvfCn20210930Codec.Decrypt("HSrm", array2);

			ValidateTargetHashTable(array2);

		}

		else

		{

			PvfDecryptor.Decrypt("GRPI", array4);

			PvfDecryptor.Decrypt("HASH", array2);

		}

		_rawGrpiBytes = array4;

		_rawHashBytes = array2;

		A(array3);

		A(pvfHeader.GroupCount, array4);

		if (IsReadOnly)

		{

			B();

		}

		A(pvfHeader.FileCount, allBytes, num2);

		_hashTable = PvfHashTable.Parse(array2);

	}



	private static void A(PvfHeader P_0, int P_1)

	{

		if (P_0.FileCount < 0 || P_0.GroupCount < 0 || P_0.HashTableSize < 0 || P_0.NameTableSize < 0 || P_0.BodySize < 0)

		{

			throw new InvalidDataException("PVF header contains a negative section size.");

		}

		checked

		{

			try

			{

				if (48 + unchecked((long)P_0.FileCount) * 24L + P_0.HashTableSize + P_0.NameTableSize + unchecked((long)P_0.GroupCount) * 8L + P_0.BodySize > P_1)

				{

					throw new InvalidDataException("PVF header sections exceed the file boundary.");

				}

			}

			catch (OverflowException innerException)

			{

				throw new InvalidDataException("PVF header section sizes overflowed.", innerException);

			}

		}

	}



	private static void ValidateTargetHeader(PvfHeader header, int dataLength)

	{

		long num = 48 + (long)header.FileCount * 24L + header.HashTableSize + header.NameTableSize + (long)header.GroupCount * 8L + header.BodySize;

		if (header.FileCount <= 0 || header.GroupCount <= 0 || header.HashTableSize < 8 || header.NameTableSize < 24 || header.BodySize <= 0 || num != dataLength)

		{

			throw new InvalidDataException("CN PVF header section lengths do not exactly describe the archive.");

		}

	}



	private static void ValidateTargetHashTable(byte[] bytes)

	{

		if (bytes.Length < 8)

		{

			throw new InvalidDataException("CN PVF hash table is truncated.");

		}

		int num = BitConverter.ToInt32(bytes, 0);

		long num2 = 4 + (long)num * 8L;

		if (num < 0 || num2 + 4 > bytes.Length)

		{

			throw new InvalidDataException("CN PVF hash entries exceed the table boundary.");

		}

		int num3 = BitConverter.ToInt32(bytes, (int)num2);

		if (num3 < 0 || num2 + 4 + (long)num3 * 4L != bytes.Length)

		{

			throw new InvalidDataException("CN PVF hash lookup lengths do not exactly describe the table.");

		}

	}



	private void B()

	{

		int num = 0;

		foreach (GrpiItem group in _groups)

		{

			if (group.CompressedSize <= num || group.CompressedSize > _bodyLength || group.OriginalSize < 0 || group.OriginalSize > 536870912)

			{

				throw new InvalidDataException("CN PVF group offsets or decoded size are out of bounds.");

			}

			num = group.CompressedSize;

		}

		if (num != _bodyLength)

		{

			throw new InvalidDataException("CN PVF final group does not end at the body boundary.");

		}

	}



	private void A(PvfFileItem P_0, int P_1)

	{

		if (P_0.ChunkIndex < 0 || P_0.ChunkIndex >= _groups.Count || P_0.DataOffset < 0 || P_0.DataSize < 0 || (long)P_0.DataOffset + (long)P_0.DataSize > _groups[P_0.ChunkIndex].OriginalSize || P_0.DataType < 0 || P_0.DataType > 3)

		{

			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(58, 1);

			defaultInterpolatedStringHandler.AppendLiteral("CN PVF file entry ");

			defaultInterpolatedStringHandler.AppendFormatted(P_1);

			defaultInterpolatedStringHandler.AppendLiteral(" has invalid group, data or type bounds.");

			throw new InvalidDataException(defaultInterpolatedStringHandler.ToStringAndClear());

		}

		A(P_0.NameOffset, false);

		A(P_0.PathOffset, true);

	}



	private void A(int P_0, bool P_1)

	{

		if (!P_1 || P_0 != -1)

		{

			if (P_0 < 0)

			{

				throw new InvalidDataException("CN PVF string offset is negative.");

			}

			int num = (((P_0 & 1) == 0) ? (P_0 >> 1) : ((P_0 >> 1) * 2));

			byte[] array = (((P_0 & 1) == 0) ? _strABuffer : _strWBuffer);

			if (array == null || num >= array.Length)

			{

				throw new InvalidDataException("CN PVF string offset is outside its name buffer.");

			}

		}

	}



	private void A(byte[] P_0)

	{

		if (IsReadOnly)

		{

			PvfCn20210930Codec.A(P_0, out _strABuffer, out _strWBuffer);

		}

		else if (P_0 != null && P_0.Length >= 16)

		{

			int num = 8;

			_strABuffer = A(P_0, ref num, "sTrA", 2859747118u);

			_strWBuffer = A(P_0, ref num, "sTrW", 2592272439u);

		}

	}



	private static byte[] A(byte[] P_0, ref int P_1, string P_2, uint P_3)

	{

		if (P_1 + 8 > P_0.Length)

		{

			return Array.Empty<byte>();

		}

		int num = BitConverter.ToInt32(P_0, P_1);

		P_1 += 4;

		BitConverter.ToInt32(P_0, P_1);

		P_1 += 4;

		int num2 = (int)(num ^ P_3);

		if (num2 <= 0 || P_1 + num2 > P_0.Length)

		{

			return Array.Empty<byte>();

		}

		byte[] array = P_0.Slice(P_1, num2);

		P_1 += num2;

		PvfDecryptor.Decrypt2(P_2, array);

		return PvfDecryptor.ZlibDecompress(array);

	}



	private unsafe void A(int P_0, byte[] P_1, int P_2)

	{

		_files.Capacity = P_0;

		Dictionary<int, string> dictionary = new Dictionary<int, string>(P_0 / 4);

		fixed (byte* ptr = P_1)

		{

			byte* ptr2 = ptr + P_2;

			for (int i = 0; i < P_0; i++)

			{

				PvfFileItem* ptr3 = (PvfFileItem*)(ptr2 + i * 24);

				PvfFileItem pvfFileItem = *ptr3;

				if (IsReadOnly)

				{

					A(pvfFileItem, i);

				}

				if (!dictionary.TryGetValue(pvfFileItem.NameOffset, out var value))

				{

					value = ResolveString(pvfFileItem.NameOffset);

					dictionary[pvfFileItem.NameOffset] = value;

				}

				if (!dictionary.TryGetValue(pvfFileItem.PathOffset, out var value2))

				{

					value2 = ResolveString(pvfFileItem.PathOffset);

					dictionary[pvfFileItem.PathOffset] = value2;

				}

				_files.Add(new PvfFileData

				{

					Name = value,

					Path = value2,

					Entry = pvfFileItem,

					Index = i

				});

				string key = A(value2, value);

				if (!_pathIndex.ContainsKey(key))

				{

					_pathIndex.Add(key, i);

				}

			}

		}

	}



	private static string A(string P_0)

	{

		if (string.IsNullOrWhiteSpace(P_0))

		{

			return string.Empty;

		}

		string text = P_0.Replace('\\', '/').Trim();

		while (text.StartsWith("./", StringComparison.Ordinal) || text.StartsWith("/", StringComparison.Ordinal))

		{

			text = (text.StartsWith("./", StringComparison.Ordinal) ? text.Substring(2) : text.Substring(1));

		}

		StringBuilder stringBuilder = new StringBuilder(text.Length);

		bool flag = false;

		string text2 = text;

		foreach (char c in text2)

		{

			if (c == '/')

			{

				if (flag)

				{

					continue;

				}

				flag = true;

			}

			else

			{

				flag = false;

			}

			stringBuilder.Append(c);

		}

		return stringBuilder.ToString().TrimEnd('/');

	}



	private static string A(string P_0, string P_1)

	{

		if (string.IsNullOrEmpty(P_0))

		{

			return A(P_1);

		}

		if (string.IsNullOrEmpty(P_1))

		{

			return A(P_0);

		}

		return A(P_0 + "/" + P_1);

	}



	private unsafe void A(int P_0, byte[] P_1)

	{

		_groups.Capacity = P_0;

		fixed (byte* ptr = P_1)

		{

			for (int i = 0; i < P_0; i++)

			{

				GrpiItem* ptr2 = (GrpiItem*)(ptr + i * 8);

				_groups.Add(*ptr2);

			}

		}

	}



	private string A(PvfFileItem P_0)

	{

		switch (P_0.DataType)

		{

		case 1:

			return a(P_0);

		case 3:

			return B(P_0);

		default:

			if (IsReadOnly)

			{

				DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(36, 1);

				defaultInterpolatedStringHandler.AppendLiteral("Unsupported CN PVF entry data type ");

				defaultInterpolatedStringHandler.AppendFormatted(P_0.DataType);

				defaultInterpolatedStringHandler.AppendLiteral(".");

				throw new InvalidDataException(defaultInterpolatedStringHandler.ToStringAndClear());

			}

			return string.Empty;

		}

	}



	private string a(int P_0, byte[] P_1)

	{

		if (P_1 == null || P_1.Length == 0)

		{

			return string.Empty;

		}

		return P_0 switch

		{

			1 => a(P_1),

			3 => Encoding.Unicode.GetString(P_1),

			_ => string.Empty,

		};

	}



	internal byte[] A(int P_0, string P_1)

	{

		a();

		if (P_1 == null)

		{

			P_1 = string.Empty;

		}

		return P_0 switch

		{

			1 => B(P_1),

			3 => Encoding.Unicode.GetBytes(P_1),

			_ => Encoding.UTF8.GetBytes(P_1),

		};

	}



	private string a(PvfFileItem P_0)

	{

		byte[] chunkData = GetChunkData(P_0.ChunkIndex);

		if (chunkData == null || P_0.DataOffset < 0 || P_0.DataSize <= 0 || P_0.DataOffset + P_0.DataSize > chunkData.Length)

		{

			return string.Empty;

		}

		byte[] array = chunkData.Slice(P_0.DataOffset, P_0.DataSize);

		return a(array);

	}



	private string a(byte[] P_0)

	{

		if (IsReadOnly && P_0.Length % 5 != 0)

		{

			throw new InvalidDataException("CN PVF script token data is truncated.");

		}

		int num = P_0.Length / 5;

		if (num == 0)

		{

			return string.Empty;

		}

		StringBuilder stringBuilder = new StringBuilder(P_0.Length * 2);

		for (int i = 0; i < num; i++)

		{

			int num2 = i * 5;

			byte b = P_0[num2];

			int num3 = BitConverter.ToInt32(P_0, num2 + 1);

			A(stringBuilder, b, num3);

		}

		return stringBuilder.ToString();

	}



	private void A(StringBuilder P_0, byte P_1, int P_2)

	{

		if (IsReadOnly && P_2 < 0 && (P_1 == 3 || P_1 == 5 || P_1 == 6 || P_1 == 7))

		{

			throw new InvalidDataException("CN PVF string token has a negative reference.");

		}

		switch (P_1)

		{

		case 0:

			P_0.Append(P_2).Append(' ');

			return;

		case 2:

			P_0.Append(BitConverter.ToSingle(BitConverter.GetBytes(P_2), 0).ToString("R", CultureInfo.InvariantCulture)).Append(' ');

			return;

		case 3:

			P_0.AppendLine().Append(ResolveString(P_2)).AppendLine();

			return;

		case 5:

			P_0.AppendLine().Append("{5=`").Append(a(ResolveString(P_2)))

				.Append("`}");

			return;

		case 6:

			P_0.Append('`').Append(a(ResolveString(P_2))).Append("` ");

			return;

		case 7:

			P_0.AppendLine().Append("{7=`").Append(a(ResolveString(P_2)))

				.Append("`}");

			return;

		}

		if (IsReadOnly)

		{

			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(118, 1);

			defaultInterpolatedStringHandler.AppendLiteral("CN PVF token type ");

			defaultInterpolatedStringHandler.AppendFormatted(P_1);

			defaultInterpolatedStringHandler.AppendLiteral(" cannot be projected as legacy text. Use ReadScriptTokens to preserve its type, value and reference.");

			throw new InvalidDataException(defaultInterpolatedStringHandler.ToStringAndClear());

		}

	}



	private static string a(string P_0)

	{

		if (!string.IsNullOrEmpty(P_0))

		{

			return P_0.Replace("`", "``");

		}

		return string.Empty;

	}



	private byte[] B(string P_0)

	{

		List<Type1Token> list = new List<Type1Token>();

		int i = 0;

		while (i < P_0.Length)

		{

			char c = P_0[i];

			if (char.IsWhiteSpace(c))

			{

				i++;

				continue;

			}

			if (c == '#')

			{

				for (; i < P_0.Length && P_0[i] != '\n'; i++)

				{

				}

				continue;

			}

			if (c == '`' && A(P_0, i, out var text, out var num))

			{

				list.Add(new Type1Token(6, A(text, false)));

				i = num;

				continue;

			}

			if (c == '{')

			{

				int num2 = A(P_0, i + 1);

				if (num2 > i)

				{

					string text2 = P_0.Substring(i, num2 - i + 1).Trim();

					if (A(text2, out var item))

					{

						list.Add(item);

						i = num2 + 1;

						continue;

					}

				}

			}

			if (c == '[')

			{

				int num3 = P_0.IndexOf(']', i + 1);

				if (num3 > i)

				{

					string text3 = P_0.Substring(i, num3 - i + 1);

					list.Add(new Type1Token(3, A(text3, false)));

					i = num3 + 1;

					continue;

				}

			}

			int num4 = i;

			for (; i < P_0.Length && !char.IsWhiteSpace(P_0[i]) && P_0[i] != '`' && P_0[i] != '{' && P_0[i] != '['; i++)

			{

			}

			if (i == num4)

			{

				i++;

				continue;

			}

			string text4 = P_0.Substring(num4, i - num4);

			float result2;

			if (int.TryParse(text4, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))

			{

				list.Add(new Type1Token(0, result));

			}

			else if (float.TryParse(text4, NumberStyles.Float, CultureInfo.InvariantCulture, out result2))

			{

				list.Add(new Type1Token(2, BitConverter.ToInt32(BitConverter.GetBytes(result2), 0)));

			}

			else

			{

				list.Add(new Type1Token(3, A(text4, false)));

			}

		}

		byte[] array = new byte[list.Count * 5];

		for (int j = 0; j < list.Count; j++)

		{

			int num5 = j * 5;

			array[num5] = list[j].Type;

			Buffer.BlockCopy(BitConverter.GetBytes(list[j].Value), 0, array, num5 + 1, 4);

		}

		return array;

	}



	private static bool A(string P_0, int P_1, out string P_2, out int P_3)

	{

		P_2 = string.Empty;

		P_3 = P_1 + 1;

		if (P_1 < 0 || P_1 >= P_0.Length || P_0[P_1] != '`')

		{

			return false;

		}

		StringBuilder stringBuilder = new StringBuilder();

		int num = P_1 + 1;

		while (num < P_0.Length)

		{

			if (P_0[num] == '`')

			{

				if (num + 1 >= P_0.Length || P_0[num + 1] != '`')

				{

					P_2 = stringBuilder.ToString();

					P_3 = num + 1;

					return true;

				}

				stringBuilder.Append('`');

				num += 2;

			}

			else

			{

				stringBuilder.Append(P_0[num]);

				num++;

			}

		}

		P_2 = stringBuilder.ToString();

		P_3 = num;

		return true;

	}



	private static int A(string P_0, int P_1)

	{

		bool flag = false;

		for (int i = P_1; i < P_0.Length; i++)

		{

			if (P_0[i] == '`')

			{

				if (flag && i + 1 < P_0.Length && P_0[i + 1] == '`')

				{

					i++;

				}

				else

				{

					flag = !flag;

				}

			}

			else if (!flag && P_0[i] == '}')

			{

				return i;

			}

		}

		return -1;

	}



	private bool A(string P_0, out Type1Token P_1)

	{

		P_1 = default;

		if (string.IsNullOrEmpty(P_0) || P_0.Length < 4 || P_0[0] != '{' || P_0[P_0.Length - 1] != '}')

		{

			return false;

		}

		byte type;

		if (P_0.StartsWith("{5=", StringComparison.OrdinalIgnoreCase))

		{

			type = 5;

		}

		else

		{

			if (!P_0.StartsWith("{7=", StringComparison.OrdinalIgnoreCase))

			{

				return false;

			}

			type = 7;

		}

		string text = P_0.Substring(3, P_0.Length - 4).Trim();

		if (text.Length >= 2 && text[0] == '`' && text[text.Length - 1] == '`')

		{

			text = text.Substring(1, text.Length - 2);

		}

		int value = (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : A(text, false));

		P_1 = new Type1Token(type, value);

		return true;

	}



	private string B(PvfFileItem P_0)

	{

		if (IsReadOnly && (P_0.DataSize & 1) != 0)

		{

			throw new InvalidDataException("CN PVF UTF-16 entry has an odd byte length.");

		}

		byte[] chunkData = GetChunkData(P_0.ChunkIndex);

		if (chunkData == null || P_0.DataOffset < 0 || P_0.DataSize <= 0 || P_0.DataOffset + P_0.DataSize > chunkData.Length)

		{

			return string.Empty;

		}

		return Encoding.Unicode.GetString(chunkData, P_0.DataOffset, P_0.DataSize);

	}



	public string ResolveString(int magicOffset)

	{

		if (IsReadOnly)

		{

			A(magicOffset, true);

			if (magicOffset == -1)

			{

				return string.Empty;

			}

			byte[] array = (((magicOffset & 1) == 0) ? _strABuffer : _strWBuffer);

			int num = (((magicOffset & 1) == 0) ? (magicOffset >> 1) : ((magicOffset >> 1) * 2));

			int num2 = (((magicOffset & 1) == 0) ? 1 : 2);

			for (int i = num; i <= array.Length - num2; i += num2)

			{

				if (array[i] == 0 && (num2 == 1 || array[i + 1] == 0))

				{

					if (num2 != 1)

					{

						return Encoding.Unicode.GetString(array, num, i - num);

					}

					return Encoding.UTF8.GetString(array, num, i - num);

				}

			}

			throw new InvalidDataException("CN PVF string has no terminator within its name buffer.");

		}

		if (magicOffset < 0)

		{

			return string.Empty;

		}

		if ((magicOffset & 1) != 0)

		{

			int num3 = (magicOffset >> 1) * 2;

			return a(_strWBuffer, num3);

		}

		int num4 = magicOffset >> 1;

		return A(_strABuffer, num4);

	}



	private static string A(byte[] P_0, int P_1)

	{

		if (P_0 == null || P_1 < 0 || P_1 >= P_0.Length)

		{

			return string.Empty;

		}

		int num = Array.IndexOf(P_0, (byte)0, P_1);

		if (num < P_1)

		{

			return string.Empty;

		}

		return Encoding.UTF8.GetString(P_0, P_1, num - P_1);

	}



	private static string a(byte[] P_0, int P_1)

	{

		if (P_0 == null || P_1 < 0 || P_1 >= P_0.Length)

		{

			return string.Empty;

		}

		for (int i = P_1; i < P_0.Length - 1; i += 2)

		{

			if (P_0[i] == 0 && P_0[i + 1] == 0)

			{

				int num = i - P_1;

				if (num <= 0)

				{

					return string.Empty;

				}

				num = num / 2 * 2;

				return Encoding.Unicode.GetString(P_0, P_1, num);

			}

		}

		int num2 = (P_0.Length - P_1) / 2 * 2;

		if (num2 <= 0)

		{

			return string.Empty;

		}

		return Encoding.Unicode.GetString(P_0, P_1, num2);

	}



	internal int A(string P_0, bool P_1 = false)

	{

		a();

		if (P_0 == null)

		{

			P_0 = string.Empty;

		}

		C();

		if (!P_1 && _strAOffsetCache.TryGetValue(P_0, out var value))

		{

			return value;

		}

		if (_strWOffsetCache.TryGetValue(P_0, out value))

		{

			return value;

		}

		if (P_1 && _strAOffsetCache.TryGetValue(P_0, out value))

		{

			return value;

		}

		if (P_1)

		{

			return C(P_0);

		}

		return b(P_0);

	}



	internal byte[] b()

	{

		a();

		byte[] array = _strABuffer ?? new byte[1];

		byte[] array2 = _strWBuffer ?? new byte[2];

		using MemoryStream memoryStream = new MemoryStream();

		if (_rawNameBytes != null && _rawNameBytes.Length >= 8)

		{

			memoryStream.Write(_rawNameBytes, 0, 8);

		}

		else

		{

			memoryStream.Write(new byte[8], 0, 8);

		}

		A(memoryStream, "sTrA", array, 2859747118u);

		A(memoryStream, "sTrW", array2, 2592272439u);

		return memoryStream.ToArray();

	}



	private void C()

	{

		if (_strAOffsetCache != null && _strWOffsetCache != null)

		{

			return;

		}

		_strAOffsetCache = new Dictionary<string, int>(StringComparer.Ordinal);

		_strWOffsetCache = new Dictionary<string, int>(StringComparer.Ordinal);

		if (_strABuffer == null)

		{

			_strABuffer = new byte[1];

		}

		if (_strWBuffer == null)

		{

			_strWBuffer = new byte[2];

		}

		int num = 0;

		while (num < _strABuffer.Length)

		{

			int num2 = Array.IndexOf(_strABuffer, (byte)0, num);

			if (num2 < 0)

			{

				num2 = _strABuffer.Length;

			}

			string key = ((num2 > num) ? Encoding.UTF8.GetString(_strABuffer, num, num2 - num) : string.Empty);

			if (!_strAOffsetCache.ContainsKey(key))

			{

				_strAOffsetCache[key] = num << 1;

			}

			num = num2 + 1;

		}

		num = 0;

		while (num + 1 < _strWBuffer.Length)

		{

			int i;

			for (i = num; i + 1 < _strWBuffer.Length && (_strWBuffer[i] != 0 || _strWBuffer[i + 1] != 0); i += 2)

			{

			}

			string key2 = ((i > num) ? Encoding.Unicode.GetString(_strWBuffer, num, i - num) : string.Empty);

			if (!_strWOffsetCache.ContainsKey(key2))

			{

				_strWOffsetCache[key2] = (num / 2 << 1) | 1;

			}

			num = i + 2;

		}

	}



	private int b(string P_0)

	{

		byte[] bytes = Encoding.UTF8.GetBytes(P_0);

		int num = ((_strABuffer != null) ? _strABuffer.Length : 0);

		byte[] array = new byte[num + bytes.Length + 1];

		if (_strABuffer != null)

		{

			Buffer.BlockCopy(_strABuffer, 0, array, 0, _strABuffer.Length);

		}

		Buffer.BlockCopy(bytes, 0, array, num, bytes.Length);

		array[^1] = 0;

		_strABuffer = array;

		int num2 = num << 1;

		_strAOffsetCache[P_0] = num2;

		return num2;

	}



	private int C(string P_0)

	{

		byte[] bytes = Encoding.Unicode.GetBytes(P_0);

		int num = ((_strWBuffer != null) ? _strWBuffer.Length : 0);

		if ((num & 1) != 0)

		{

			num++;

		}

		byte[] array = new byte[num + bytes.Length + 2];

		if (_strWBuffer != null)

		{

			Buffer.BlockCopy(_strWBuffer, 0, array, 0, _strWBuffer.Length);

		}

		Buffer.BlockCopy(bytes, 0, array, num, bytes.Length);

		_strWBuffer = array;

		int num2 = (num / 2 << 1) | 1;

		_strWOffsetCache[P_0] = num2;

		return num2;

	}



	private static void A(Stream P_0, string P_1, byte[] P_2, uint P_3)

	{

		if (P_2 == null || P_2.Length == 0)

		{

			P_2 = ((P_1 == "sTrW") ? new byte[2] : new byte[1]);

		}

		byte[] array = (byte[])PvfDecryptor.ZlibCompress(P_2).Clone();

		PvfDecryptor.Decrypt2(P_1, array);

		A(P_0, (int)(array.Length ^ P_3));

		A(P_0, P_2.Length ^ array.Length);

		P_0.Write(array, 0, array.Length);

	}



	private static void A(Stream P_0, int P_1)

	{

		byte[] bytes = BitConverter.GetBytes(P_1);

		P_0.Write(bytes, 0, bytes.Length);

	}



	private static void A(string P_0, out string P_1, out string P_2)

	{

		string text = A(P_0);

		int num = text.LastIndexOf('/');

		if (num < 0)

		{

			P_1 = string.Empty;

			P_2 = text;

		}

		else

		{

			P_1 = text.Substring(0, num);

			P_2 = text.Substring(num + 1);

		}

	}



	public PvfHashTable RebuildHashTable()

	{

		PvfFileItem[] array = new PvfFileItem[_files.Count];

		for (int i = 0; i < _files.Count; i++)

		{

			array[i] = _files[i].Entry;

		}

		return PvfHashTable.Build(array, ResolveString);

	}



	public void SaveAs(string outputPath, Action<int, int> onProgress = null)

	{

		a();

		if (_overlay.Count == 0 && _files.Count == _header.FileCount)

		{

			File.WriteAllBytes(outputPath, ToBytes());

			return;

		}

		HashSet<int> hashSet = new HashSet<int>();

		List<int> list = new List<int>();

		for (int i = 0; i < _files.Count; i++)

		{

			PvfFileItem entry = _files[i].Entry;

			if (entry.ChunkIndex < 0 || entry.ChunkIndex >= _groups.Count)

			{

				list.Add(i);

			}

			else if (_overlay.ContainsKey(i))

			{

				hashSet.Add(entry.ChunkIndex);

			}

		}

		int count = _groups.Count;

		string directoryName = Path.GetDirectoryName(outputPath);

		if (!string.IsNullOrEmpty(directoryName) && !Directory.Exists(directoryName))

		{

			Directory.CreateDirectory(directoryName);

		}

		string path = outputPath + ".body.tmp";

		List<GrpiItem> list2 = new List<GrpiItem>(count + ((list.Count > 0) ? 1 : 0));

		PvfFileItem[] array = new PvfFileItem[_files.Count];

		for (int j = 0; j < _files.Count; j++)

		{

			array[j] = _files[j].Entry;

		}

		int num = 0;

		try

		{

			using (FileStream fileStream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 262144))

			{

				for (int k = 0; k < count; k++)

				{

					if (!hashSet.Contains(k))

					{

						byte[] chunkRawEncrypted = GetChunkRawEncrypted(k);

						if (chunkRawEncrypted != null)

						{

							fileStream.Write(chunkRawEncrypted, 0, chunkRawEncrypted.Length);

							num += chunkRawEncrypted.Length;

							list2.Add(new GrpiItem

							{

								CompressedSize = num,

								OriginalSize = _groups[k].OriginalSize

							});

						}

					}

					else

					{

						byte[] chunkData = GetChunkData(k);

						byte[] array2 = A(k, chunkData, array);

						byte[] array3 = (byte[])PvfDecryptor.ZlibCompress(array2).Clone();

						PvfDecryptor.Decrypt("BodY", array3);

						fileStream.Write(array3, 0, array3.Length);

						num += array3.Length;

						list2.Add(new GrpiItem

						{

							CompressedSize = num,

							OriginalSize = array2.Length

						});

					}

					if (onProgress != null && (k % 100 == 0 || k == count - 1))

					{

						onProgress(k + 1, count + ((list.Count > 0) ? 1 : 0));

					}

				}

				if (list.Count > 0)

				{

					int count2 = list2.Count;

					using (MemoryStream memoryStream = new MemoryStream())

					{

						foreach (int item in list)

						{

							if (!_overlay.TryGetValue(item, out var value) || value == null)

							{

								value = Array.Empty<byte>();

							}

							PvfFileItem pvfFileItem = array[item];

							pvfFileItem.ChunkIndex = count2;

							pvfFileItem.DataOffset = (int)memoryStream.Position;

							pvfFileItem.DataSize = value.Length;

							if (value.Length != 0)

							{

								memoryStream.Write(value, 0, value.Length);

							}

							array[item] = pvfFileItem;

						}

						byte[] array4 = memoryStream.ToArray();

						if (array4.Length != 0)

						{

							byte[] array5 = (byte[])PvfDecryptor.ZlibCompress(array4).Clone();

							PvfDecryptor.Decrypt("BodY", array5);

							fileStream.Write(array5, 0, array5.Length);

							num += array5.Length;

							list2.Add(new GrpiItem

							{

								CompressedSize = num,

								OriginalSize = array4.Length

							});

						}

						else if (count2 > 0)

						{

							foreach (int item2 in list)

							{

								PvfFileItem pvfFileItem2 = array[item2];

								pvfFileItem2.ChunkIndex = count2 - 1;

								pvfFileItem2.DataOffset = 0;

								pvfFileItem2.DataSize = 0;

								array[item2] = pvfFileItem2;

							}

						}

					}

					onProgress?.Invoke(count + 1, count + 1);

				}

			}

			byte[] array6 = new byte[array.Length * 24];

			for (int l = 0; l < array.Length; l++)

			{

				Array.Copy(A<PvfFileItem>(array[l]), 0, array6, l * 24, 24);

			}

			byte[] array7 = PvfHashTable.Build(array, ResolveString).ToBytes();

			PvfDecryptor.Decrypt("HASH", array7);

			byte[] array8 = b();

			byte[] array9 = new byte[list2.Count * 8];

			for (int m = 0; m < list2.Count; m++)

			{

				Array.Copy(A(list2[m]), 0, array9, m * 8, 8);

			}

			PvfDecryptor.Decrypt("GRPI", array9);

			PvfHeader header = _header;

			header.FileCount = array.Length;

			header.BodySize = num;

			header.GroupCount = list2.Count;

			header.HashTableSize = array7.Length;

			header.NameTableSize = array8.Length;

			byte[] array10 = A(header);

			PvfDecryptor.Decrypt("HeaD", array10);

			using FileStream fileStream2 = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1048576);

			fileStream2.Write(array10, 0, 48);

			fileStream2.Write(array6, 0, array6.Length);

			fileStream2.Write(array7, 0, array7.Length);

			fileStream2.Write(array8, 0, array8.Length);

			fileStream2.Write(array9, 0, array9.Length);

			using FileStream fileStream3 = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 262144);

			byte[] array11 = new byte[262144];

			int count3;

			while ((count3 = fileStream3.Read(array11, 0, array11.Length)) > 0)

			{

				fileStream2.Write(array11, 0, count3);

			}

		}

		finally

		{

			try

			{

				if (File.Exists(path))

				{

					File.Delete(path);

				}

			}

			catch

			{

			}

		}

	}



	private byte[] A(int P_0, byte[] P_1, PvfFileItem[] P_2)

	{

		List<(int, int, int, byte[])> list = new List<(int, int, int, byte[])>();

		for (int i = 0; i < _files.Count; i++)

		{

			PvfFileItem entry = _files[i].Entry;

			bool flag = _overlay.TryGetValue(i, out var value);

			if (entry.ChunkIndex == P_0 && (entry.DataSize > 0 || flag))

			{

				list.Add((entry.DataOffset, entry.DataSize, i, flag ? value : null));

			}

		}

		list.Sort(((int origOffset, int origSize, int fileIndex, byte[] newData) a, (int origOffset, int origSize, int fileIndex, byte[] newData) b) => a.origOffset.CompareTo(b.origOffset));

		MemoryStream memoryStream = new MemoryStream();

		int num = 0;

		foreach (var item in list)

		{

			if (item.Item1 > num && P_1 != null)

			{

				memoryStream.Write(P_1, num, item.Item1 - num);

			}

			PvfFileItem pvfFileItem = P_2[item.Item3];

			pvfFileItem.DataOffset = (int)memoryStream.Position;

			if (item.Item4 != null)

			{

				memoryStream.Write(item.Item4, 0, item.Item4.Length);

				pvfFileItem.DataSize = item.Item4.Length;

			}

			else if (P_1 != null && item.Item1 >= 0 && item.Item1 + item.Item2 <= P_1.Length)

			{

				memoryStream.Write(P_1, item.Item1, item.Item2);

			}

			P_2[item.Item3] = pvfFileItem;

			num = item.Item1 + item.Item2;

		}

		if (P_1 != null && num < P_1.Length)

		{

			memoryStream.Write(P_1, num, P_1.Length - num);

		}

		return memoryStream.ToArray();

	}



	public void Dispose()

	{

		if (!_disposed)

		{

			_disposed = true;

			_strABuffer = null;

			_strWBuffer = null;

			_bodyBuffer = null;

			_rawTableBytes = null;

			_rawHashBytes = null;

			_rawNameBytes = null;

			_rawGrpiBytes = null;

			_strAOffsetCache = null;

			_strWOffsetCache = null;

			_files.Clear();

			_groups.Clear();

			_overlay.Clear();

			_chunkCache.Clear();

		}

	}



	[CompilerGenerated]

	private byte[] A(int P_0)

	{

		GrpiItem grpiItem = ((P_0 > 0) ? _groups[P_0 - 1] : default(GrpiItem));

		GrpiItem grpiItem2 = _groups[P_0];

		int num = _bodyOffset + grpiItem.CompressedSize;

		int num2 = grpiItem2.CompressedSize - grpiItem.CompressedSize;

		if (num2 <= 0 || num + num2 > _bodyOffset + _bodyLength)

		{

			return null;

		}

		byte[] array = new byte[num2];

		Buffer.BlockCopy(_bodyBuffer, num, array, 0, num2);

		if (IsReadOnly)

		{

			PvfCn20210930Codec.Decrypt("mAIn", array);

			return PvfDecryptor.ZlibDecompress(array, grpiItem2.OriginalSize);

		}

		PvfDecryptor.Decrypt("BodY", array);

		return PvfDecryptor.ZlibDecompress(array);

	}

}

