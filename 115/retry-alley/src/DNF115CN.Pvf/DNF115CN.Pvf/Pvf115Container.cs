using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Pvf;

public static class Pvf115Container
{
	public const int PageSize = 10485760;

	public const int PageGuardSize = 10240;

	public const int PageKeySize = 32;

	public const int MetadataAlignment = 256;

	private const string PemBegin = "-----BEGIN PRIVATE KEY-----";

	private const string PemEnd = "-----END PRIVATE KEY-----";

	private const int MetadataKeyHexLength = 64;

	private const int BlockSize = 16;

	public static Pvf115KeyMaterial Unprotect(byte[] archive, ReadOnlySpan<byte> executable, ReadOnlySpan<byte> sealedKeys)
	{
		ArgumentNullException.ThrowIfNull(archive, "archive");
		if (archive.Length < 48)
		{
			throw new PvfFormatException($"pvf archive is shorter than a header ({archive.Length}B)");
		}
		byte[] array = UnsealPageKeyTable(executable, sealedKeys);
		IReadOnlyList<byte[]> readOnlyList = MetadataKeyCandidates(executable);
		// 56.2.17 适配：sk.dat 解封出的页密钥数 >= PVF 实际所需 guards（不是严格相等）。
		// 官方 56.2.17 客户端给 92 个 key，PVF 只需 82 个 ⇒ 原版严格相等判据会误拒。
		long required = archive.Length < PageGuardSize ? 0L : (archive.Length - (long)PageGuardSize) / PageSize + 1L;
		if (array.Length / PageKeySize < required)
		{
			throw new PvfFormatException($"Page-key count does not match the current PVF (have {array.Length / PageKeySize}, need {required})");
		}
		if (readOnlyList.Count == 0)
		{
			throw new PvfFormatException("DNF.exe contains no 64-character hexadecimal metadata key candidate");
		}
		foreach (byte[] item in readOnlyList)
		{
			byte[] array2 = (byte[])array.Clone();
			UnwrapPageKeyTable(array2, item);
			if (HeaderDecryptsWith(archive, array2))
			{
				int pagesDecrypted = DecryptPageGuards(archive, array2);
				return new Pvf115KeyMaterial(item, array2, pagesDecrypted);
			}
		}
		throw new PvfFormatException($"none of the {readOnlyList.Count} metadata key candidate(s) decrypt the pvf header");
	}

	public static byte[] UnsealPageKeyTable(ReadOnlySpan<byte> executable, ReadOnlySpan<byte> sealedKeys)
	{
		byte[] bytes = Encoding.ASCII.GetBytes("-----BEGIN PRIVATE KEY-----");
		byte[] bytes2 = Encoding.ASCII.GetBytes("-----END PRIVATE KEY-----");
		int num = 0;
		while (num < executable.Length)
		{
			int num2 = executable.Slice(num).IndexOf(bytes);
			if (num2 < 0)
			{
				break;
			}
			int num3 = num + num2;
			int num4 = executable.Slice(num3).IndexOf(bytes2);
			if (num4 < 0)
			{
				break;
			}
			num = num3 + num4 + bytes2.Length;
			try
			{
				using RSA rSA = RSA.Create();
				Encoding aSCII = Encoding.ASCII;
				int num5 = num3;
				rSA.ImportFromPem(aSCII.GetString(executable.Slice(num5, num - num5)).AsSpan());
				int num6 = rSA.KeySize / 8;
				if (sealedKeys.Length == 0 || sealedKeys.Length % num6 != 0)
				{
					continue;
				}
				List<byte> list = new List<byte>();
				for (int i = 0; i < sealedKeys.Length; i += num6)
				{
					byte[] array = rSA.Decrypt(sealedKeys.Slice(i, num6).ToArray(), RSAEncryptionPadding.Pkcs1);
					if (array.Length == 0)
					{
						throw new CryptographicException("Empty page-key block");
					}
					list.AddRange(array);
				}
				if (list.Count <= 0 || list.Count % 32 != 0)
				{
					continue;
				}
				return list.ToArray();
			}
			catch (Exception ex) when (((ex is CryptographicException || ex is ArgumentException) ? 1 : 0) != 0)
			{
			}
		}
		throw new PvfFormatException("No private key in DNF.exe decrypts the complete sk.dat page-key table");
	}

	public static void UnwrapPageKeyTable(Span<byte> table, ReadOnlySpan<byte> metadataKey)
	{
		int num = table.Length & -256;
		if (num != 0)
		{
			DecryptCbcInPlace(table.Slice(0, num), metadataKey);
		}
	}

	public static int DecryptPageGuards(Span<byte> archive, ReadOnlySpan<byte> pageKeyTable)
	{
		int num = 0;
		for (int i = 0; (i + 1) * 32 <= pageKeyTable.Length; i++)
		{
			long num2 = (long)i * 10485760L;
			if (num2 + 10240 > archive.Length)
			{
				break;
			}
			DecryptCbcInPlace(archive.Slice((int)num2, 10240), pageKeyTable.Slice(i * 32, 32));
			num++;
		}
		return num;
	}

	public static IReadOnlyList<byte[]> MetadataKeyCandidates(ReadOnlySpan<byte> executable)
	{
		List<byte[]> list = new List<byte[]>();
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		int num = 0;
		for (int i = 0; i <= executable.Length; i++)
		{
			if (i < executable.Length && IsHexDigit(executable[i]))
			{
				num++;
				continue;
			}
			if (num == 64)
			{
				string text = Encoding.ASCII.GetString(executable.Slice(i - 64, 64));
				if (hashSet.Add(text.ToUpperInvariant()))
				{
					list.Add(Convert.FromHexString(text));
				}
			}
			num = 0;
		}
		return list;
	}

	private static bool IsHexDigit(byte value)
	{
		if ((value < 48 || value > 57) && (value < 97 || value > 102))
		{
			if (value >= 65)
			{
				return value <= 70;
			}
			return false;
		}
		return true;
	}

	private static bool HeaderDecryptsWith(ReadOnlySpan<byte> archive, ReadOnlySpan<byte> pageKeys)
	{
		if (pageKeys.Length < 32 || archive.Length < 48)
		{
			return false;
		}
		Span<byte> span = stackalloc byte[48];
		archive.Slice(0, 48).CopyTo(span);
		DecryptCbcInPlace(span, pageKeys.Slice(0, 32));
		PvfSectionKeys pvfSectionKeys = PvfLayout.KeysFor(PvfArchiveFormat.Paged115);
		PvfCipher.Transform(pvfSectionKeys.Header, span, pvfSectionKeys.Scheme, 2531011u);
		return BinaryPrimitives.ReadUInt32LittleEndian(span) == 1768975214;
	}

	private static void DecryptCbcInPlace(Span<byte> buffer, ReadOnlySpan<byte> key)
	{
		if (key.Length != 32)
		{
			throw new PvfFormatException($"page key must be {32}B, got {key.Length}B");
		}
		if (buffer.Length % 16 != 0)
		{
			throw new PvfFormatException($"cbc region must be a multiple of the {16}B block, got {buffer.Length}B");
		}
		using Aes aes = Aes.Create();
		aes.Key = key.ToArray();
		byte[] array = buffer.ToArray();
		Aes aes2 = aes;
		ReadOnlySpan<byte> ciphertext = array;
		Span<byte> span = stackalloc byte[16];
		aes2.DecryptCbc(ciphertext, span, buffer, PaddingMode.None);
	}
}
