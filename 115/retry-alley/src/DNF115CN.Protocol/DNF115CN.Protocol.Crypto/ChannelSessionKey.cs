using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Protocol.Crypto;

public sealed class ChannelSessionKey
{
	public const int SeedLength = 32;

	public const int KeyLength = 16;

	private readonly TimeProvider _time;

	public string Suffix { get; }

	public DateOnly Today => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

	public ChannelSessionKey(string suffix, TimeProvider? time = null)
	{
		if (string.IsNullOrEmpty(suffix) || suffix.Length > 24 || suffix.Any((char c) => c > '\u007f'))
		{
			throw new ArgumentException("密钥后缀必须是不超过 24 字符的 ASCII 文本", "suffix");
		}
		Suffix = suffix;
		_time = time ?? TimeProvider.System;
	}

	public byte[] BuildSeed()
	{
		return BuildSeed(Today, Suffix);
	}

	public static byte[] BuildSeed(DateOnly date, string suffix)
	{
		byte[] array = new byte[32];
		string text = date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + suffix;
		Encoding.ASCII.GetBytes(text.AsSpan(), array);
		return array;
	}

	public byte[] BuildKey()
	{
		return BuildSeed()[..16];
	}

	public byte[] Encrypt(ReadOnlySpan<byte> plaintext)
	{
		byte[] array = new byte[(plaintext.Length + 16 - 1) / 16 * 16];
		plaintext.CopyTo(array);
		using Aes aes = Aes.Create();
		aes.Key = BuildKey();
		return aes.EncryptEcb(array, PaddingMode.None);
	}

	public byte[] Decrypt(ReadOnlySpan<byte> ciphertext)
	{
		int length = ciphertext.Length / 16 * 16;
		using Aes aes = Aes.Create();
		aes.Key = BuildKey();
		return aes.DecryptEcb(ciphertext.Slice(0, length), PaddingMode.None);
	}

	public byte[] Wrap(ReadOnlySpan<byte> plaintext)
	{
		return ZlibCompress(Encrypt(plaintext));
	}

	public byte[] Unwrap(ReadOnlySpan<byte> wireBody)
	{
		return Decrypt(ZlibDecompress(wireBody));
	}

	public static byte[] ZlibCompress(ReadOnlySpan<byte> data)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(data);
		}
		return memoryStream.ToArray();
	}

	public static byte[] ZlibDecompress(ReadOnlySpan<byte> data)
	{
		using MemoryStream stream = new MemoryStream(data.ToArray());
		using ZLibStream zLibStream = new ZLibStream(stream, CompressionMode.Decompress);
		using MemoryStream memoryStream = new MemoryStream();
		zLibStream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}
}
