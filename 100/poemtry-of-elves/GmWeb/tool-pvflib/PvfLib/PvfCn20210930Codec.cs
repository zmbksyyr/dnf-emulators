using System;

using System.Buffers.Binary;

using System.IO;

using System.Linq;

using System.Reflection.PortableExecutable;

using System.Security.Cryptography;

using System.Text;



namespace PvfLib;



internal static class PvfCn20210930Codec

{

	private const string ClientSha256 = "5A578D9AC83B9A7A9BBB465BE943ABC6BF7CB296F6241B546541C3FD161E9EDC";



	private const int SegmentSize = 10485760;



	private const int EncryptedPrefixSize = 10240;



	internal const int MaximumDecodedSectionSize = 536870912;



	internal static byte[] A(string P_0, string P_1)

	{

		string directoryName = Path.GetDirectoryName(Path.GetFullPath(P_0));

		string text = Path.Combine(directoryName, "sk.dat");

		if (!File.Exists(text))

		{

			throw new FileNotFoundException("CN 34.0.44.3 PVF requires its adjacent sk.dat.", text);

		}

		if (string.IsNullOrWhiteSpace(P_1))

		{

			P_1 = Path.Combine(directoryName, "DNF.exe");

		}

		if (!File.Exists(P_1))

		{

			throw new FileNotFoundException("CN 34.0.44.3 PVF requires its verified client EXE.", P_1);

		}

		long length = new FileInfo(P_0).Length;

		if (length < 10240 || length > int.MaxValue)

		{

			throw new InvalidDataException("CN PVF length cannot contain the required encrypted prefix or exceeds the supported in-memory limit.");

		}

		int num;

		checked

		{

			num = (int)unchecked(checked(length + 10485760 - 1) / 10485760);

		}

		if (((long)num - 1L) * 10485760 + 10240 > length)

		{

			throw new InvalidDataException("CN PVF final encrypted prefix exceeds the file boundary.");

		}

		byte[] array = A(text, P_1, num);

		try

		{

			return A(array, File.ReadAllBytes(P_0), num, length);

		}

		finally

		{

			CryptographicOperations.ZeroMemory(array);

		}

	}



	/// <summary>

	/// 与 DNF.exe 无关的解包入口：直接用密钥档案（RSA 私钥 + 主密钥）解出分段 AES 密钥。

	/// 用于客户端 EXE 不是官方 34.0.44.3 构建、但 Script.pvf 仍使用官方封包格式的私服客户端。

	/// </summary>

	internal static byte[] DecodeWithKeyProfile(string archivePath, string keyFilePath, string rsaPem, string masterKeyHex)

	{

		if (string.IsNullOrWhiteSpace(rsaPem))

		{

			throw new ArgumentException("PVF 密钥档案缺少 rsaPem。", "rsaPem");

		}

		if (string.IsNullOrWhiteSpace(masterKeyHex))

		{

			throw new ArgumentException("PVF 密钥档案缺少 masterKey。", "masterKeyHex");

		}

		string directoryName = Path.GetDirectoryName(Path.GetFullPath(archivePath));

		if (string.IsNullOrWhiteSpace(keyFilePath))

		{

			keyFilePath = ResolveDefaultKeyFile(directoryName);

		}

		if (!File.Exists(keyFilePath))

		{

			throw new FileNotFoundException("找不到 PVF 密钥文件（sk.dat）。", keyFilePath);

		}

		long length = new FileInfo(archivePath).Length;

		if (length < 10240 || length > int.MaxValue)

		{

			throw new InvalidDataException("PVF 长度不在支持范围内。");

		}

		int num = (int)unchecked((length + 10485760 - 1) / 10485760);

		if (((long)num - 1L) * 10485760 + 10240 > length)

		{

			throw new InvalidDataException("PVF 长度与分段规则不符。");

		}

		byte[] array = DeriveKeysFromProfile(keyFilePath, rsaPem, masterKeyHex, num);

		try

		{

			return A(array, File.ReadAllBytes(archivePath), num, length);

		}

		finally

		{

			CryptographicOperations.ZeroMemory(array);

		}

	}



	private static string ResolveDefaultKeyFile(string directoryName)

	{

		foreach (string candidate in Directory.EnumerateFiles(directoryName))

		{

			if (string.Equals(Path.GetFileName(candidate), "sk.dat", StringComparison.OrdinalIgnoreCase))

			{

				return candidate;

			}

		}

		return Path.Combine(directoryName, "sk.dat");

	}



	private static byte[] A(byte[] P_0, byte[] P_1, int P_2, long P_3)

	{

		if (P_1.Length != P_3)

		{

			throw new InvalidDataException("读取到的 PVF 长度与文件长度不一致。");

		}

		for (int i = 0; i < P_2; i++)

		{

			int num = checked(i * 10485760);

			using Aes aes = Aes.Create();

			aes.Key = P_0.AsSpan(i * 32, 32).ToArray();

			aes.DecryptCbc(P_1.AsSpan(num, 10240), new byte[16], PaddingMode.None).CopyTo(P_1, num);

		}

		return P_1;

	}



	private static byte[] DeriveKeysFromProfile(string keyFilePath, string rsaPem, string masterKeyHex, int segmentCount)

	{

		using RSA rSA = RSA.Create();

		rSA.ImportFromPem(rsaPem);

		byte[] array = Convert.FromHexString(masterKeyHex);

		try

		{

			if (rSA.KeySize != 1024 || array.Length != 32)

			{

				throw new InvalidDataException("PVF 密钥档案格式不正确（需要 1024 位 RSA 与 32 字节主密钥）。");

			}

			long length = new FileInfo(keyFilePath).Length;

			int num = rSA.KeySize / 8;

			long num2 = ((long)segmentCount * 32L + num - 12) / (num - 11) * num;

			if (length <= 0 || length % num != 0L || length > num2)

			{

				throw new InvalidDataException("PVF 密钥文件长度与分段数不匹配。");

			}

			byte[] array2 = File.ReadAllBytes(keyFilePath);

			using MemoryStream memoryStream = new MemoryStream();

			for (int i = 0; i < array2.Length; i += num)

			{

				byte[] array3 = rSA.Decrypt(array2.AsSpan(i, num).ToArray(), RSAEncryptionPadding.Pkcs1);

				memoryStream.Write(array3, 0, array3.Length);

				CryptographicOperations.ZeroMemory(array3);

			}

			byte[] array4 = memoryStream.ToArray();

			if (array4.Length != segmentCount * 32)

			{

				CryptographicOperations.ZeroMemory(array4);

				throw new InvalidDataException("PVF 密钥档案解出的分段密钥数量不足。");

			}

			int num3 = array4.Length & -256;

			if (num3 != 0)

			{

				using Aes aes = Aes.Create();

				aes.Key = array;

				byte[] array5 = aes.DecryptCbc(array4.AsSpan(0, num3), new byte[16], PaddingMode.None);

				array5.CopyTo(array4, 0);

				CryptographicOperations.ZeroMemory(array5);

			}

			return array4;

		}

		catch (CryptographicException innerException)

		{

			throw new InvalidDataException("PVF 密钥档案无法解开 sk.dat（RSA 解密失败）。", innerException);

		}

		finally

		{

			CryptographicOperations.ZeroMemory(array);

		}

	}



	private static byte[] A(string P_0, string P_1, int P_2)

	{

		using FileStream fileStream = File.OpenRead(P_1);

		if (!Convert.ToHexString(SHA256.HashData(fileStream)).Equals("5A578D9AC83B9A7A9BBB465BE943ABC6BF7CB296F6241B546541C3FD161E9EDC", StringComparison.Ordinal))

		{

			throw new InvalidDataException("CN PVF codec client EXE fingerprint is not the verified 34.0.44.3 build.");

		}

		fileStream.Position = 0L;

		using PEReader pEReader = new PEReader(fileStream);

		using RSA rSA = RSA.Create();

		rSA.ImportFromPem(A(pEReader, 143782320));

		byte[] array = Convert.FromHexString(A(pEReader, 143783248));

		try

		{

			if (rSA.KeySize != 1024 || array.Length != 32)

			{

				throw new InvalidDataException("CN PVF algorithm constant dimensions differ from the verified build.");

			}

			long length = new FileInfo(P_0).Length;

			int num = rSA.KeySize / 8;

			long num2 = ((long)P_2 * 32L + num - 12) / (num - 11) * num;

			if (length <= 0 || length % num != 0L || length > num2)

			{

				throw new InvalidDataException("CN PVF sk.dat block count is invalid for this archive length.");

			}

			byte[] array2 = File.ReadAllBytes(P_0);

			if (array2.Length != length)

			{

				throw new InvalidDataException("CN PVF sk.dat length changed while reading.");

			}

			using MemoryStream memoryStream = new MemoryStream();

			for (int i = 0; i < array2.Length; i += num)

			{

				byte[] array3 = rSA.Decrypt(array2.AsSpan(i, num).ToArray(), RSAEncryptionPadding.Pkcs1);

				memoryStream.Write(array3, 0, array3.Length);

				CryptographicOperations.ZeroMemory(array3);

			}

			byte[] array4 = memoryStream.ToArray();

			if (array4.Length != P_2 * 32)

			{

				CryptographicOperations.ZeroMemory(array4);

				throw new InvalidDataException("CN PVF sk.dat does not contain exactly one 32-byte key per archive segment.");

			}

			int num3 = array4.Length & -256;

			if (num3 != 0)

			{

				using Aes aes = Aes.Create();

				aes.Key = array;

				byte[] array5 = aes.DecryptCbc(array4.AsSpan(0, num3), new byte[16], PaddingMode.None);

				array5.CopyTo(array4, 0);

				CryptographicOperations.ZeroMemory(array5);

			}

			return array4;

		}

		catch (CryptographicException innerException)

		{

			throw new InvalidDataException("CN PVF sk.dat cryptographic validation failed.", innerException);

		}

		finally

		{

			CryptographicOperations.ZeroMemory(array);

		}

	}



	private static string A(PEReader P_0, int P_1)

	{

		byte[] array = P_0.GetSectionData(P_1).GetContent(0, 2048).ToArray();

		int num = Array.IndexOf(array, (byte)0);

		if (num < 0)

		{

			throw new InvalidDataException("CN PVF client constant has no bounded string terminator.");

		}

		return Encoding.ASCII.GetString(array, 0, num);

	}



	internal static void Decrypt(string key, byte[] buffer, bool stringTable = false)

	{

		if (key == null || key.Length != 4 || buffer == null)

		{

			throw new ArgumentException("CN PVF inner cipher requires a four-character key and a buffer.");

		}

		uint num = (stringTable ? 2531017u : 2531011u);

		uint num2 = (uint)(866031377 * key[0] + 915 * (key[3] + 915 * (key[2] + 915 * key[1])));

		int i;

		for (i = 0; i <= buffer.Length - 4; i += 4)

		{

			uint num3 = 214013 * num2 + num;

			num2 = 214013 * num3 + num;

			uint num4 = (num2 >> 16) + (num3 & 0xFFFF0000u);

			uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i, 4));

			BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(i, 4), num5 ^ num4);

		}

		if (i < buffer.Length)

		{

			uint num6 = 214013 * num2 + num;

			uint num7 = 214013 * num6 + num;

			uint num8 = (num6 & 0xFFFF0000u) + (num7 >> 16);

			int num9 = 0;

			while (i < buffer.Length)

			{

				buffer[i] ^= (byte)(num8 >> num9 * 8);

				i++;

				num9++;

			}

		}

	}



	internal static void A(byte[] P_0, out byte[] P_1, out byte[] P_2)

	{

		if (P_0 == null || P_0.Length < 24)

		{

			throw new InvalidDataException("CN PVF name table is truncated.");

		}

		int num = 8;

		P_1 = A(P_0, ref num, "stAs", 3886938090u);

		P_2 = A(P_0, ref num, "stWs", 3101599660u);

		if (num != P_0.Length || (P_2.Length & 1) != 0)

		{

			throw new InvalidDataException("CN PVF name table length or UTF-16 alignment is invalid.");

		}

	}



	private static byte[] A(byte[] P_0, ref int P_1, string P_2, uint P_3)

	{

		if (P_1 < 0 || P_1 > P_0.Length - 8)

		{

			throw new InvalidDataException("CN PVF name-section header is truncated.");

		}

		uint num = BinaryPrimitives.ReadUInt32LittleEndian(P_0.AsSpan(P_1, 4)) ^ P_3;

		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(P_0.AsSpan(P_1 + 4, 4)) ^ num;

		P_1 += 8;

		if (num < 6 || num > P_0.Length - P_1 || num2 == 0 || num2 > 536870912)

		{

			throw new InvalidDataException("CN PVF name-section size is out of bounds.");

		}

		byte[] array = P_0.AsSpan(P_1, (int)num).ToArray();

		P_1 += (int)num;

		Decrypt(P_2, array, stringTable: true);

		byte[] array2 = PvfDecryptor.ZlibDecompress(array, (int)num2);

		if (array2.Length != num2)

		{

			throw new InvalidDataException("CN PVF decoded name-section length differs from its declaration.");

		}

		return array2;

	}

}

