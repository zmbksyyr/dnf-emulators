using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;

namespace Serve100.GameWorld.NativePvf100.NativePvf100;

public static class PvfDecryptor
{
	private static readonly byte[] ZlibHeader = new byte[2] { 120, 156 };

	private const uint AdlerBase = 65521u;

	public static byte[] ZlibCompress(byte[] data)
	{
		if (data == null || data.Length == 0)
		{
			return Array.Empty<byte>();
		}
		using MemoryStream memoryStream = new MemoryStream(data.Length / 2);
		memoryStream.Write(ZlibHeader, 0, ZlibHeader.Length);
		byte[] array;
		using (MemoryStream memoryStream2 = new MemoryStream())
		{
			using (DeflateStream deflateStream = new DeflateStream(memoryStream2, CompressionMode.Compress, leaveOpen: true))
			{
				deflateStream.Write(data, 0, data.Length);
			}
			array = memoryStream2.ToArray();
		}
		memoryStream.Write(array, 0, array.Length);
		byte[] bytes = BitConverter.GetBytes(Adler32(data));
		if (BitConverter.IsLittleEndian)
		{
			Array.Reverse(bytes);
		}
		memoryStream.Write(bytes, 0, bytes.Length);
		return memoryStream.ToArray();
	}

	public static byte[] ZlibDecompress(byte[] compressed)
	{
		if (compressed == null || compressed.Length < 6)
		{
			throw new ArgumentException("压缩数据长度不足");
		}
		if (compressed[0] != 120)
		{
			throw new ArgumentException("无效的 Zlib 头");
		}
		uint num = ReadBigEndianUInt32(compressed, compressed.Length - 4);
		int num2 = compressed.Length - 6;
		byte[] array;
		using (MemoryStream stream = new MemoryStream(compressed, 2, num2))
		{
			using DeflateStream deflateStream = new DeflateStream(stream, CompressionMode.Decompress);
			using MemoryStream memoryStream = new MemoryStream(num2 * 4);
			deflateStream.CopyTo(memoryStream);
			array = memoryStream.ToArray();
		}
		uint num3 = Adler32(array);
		if (num != num3)
		{
			throw new InvalidDataException($"Adler32 校验失败: 期望 0x{num:X8}, 实际 0x{num3:X8}");
		}
		return array;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static void DecryptGuard(byte[] buf)
	{
		if (buf != null && buf.Length >= 28)
		{
			for (int i = 24; i < 28; i++)
			{
				buf[i] ^= 85;
			}
		}
	}

	public static int Decrypt(string key, byte[] buf)
	{
		return DecryptCore(key, buf, 2531011);
	}

	public static int Decrypt2(string key, byte[] buf)
	{
		return DecryptCore(key, buf, 2531017);
	}

	public static int DecryptProtected(string key, byte[] buf)
	{
		return DecryptProtectedCore(key, buf, 2531011u);
	}

	public static int DecryptPString(string key, byte[] buf)
	{
		return DecryptProtectedCore(key, buf, 2531017u);
	}

	private static int DecryptCore(string key, byte[] buf, int magic)
	{
		if (string.IsNullOrEmpty(key) || buf == null || buf.Length == 0)
		{
			return 0;
		}
		byte[] bytes = Encoding.ASCII.GetBytes(key);
		if (bytes.Length < 4)
		{
			return 0;
		}
		int num = buf.Length;
		int num2 = num;
		int num3 = 1988257537 * bytes[0] + 449 * (bytes[3] + 449 * (bytes[2] + 449 * bytes[1]));
		if (num >= 4)
		{
			int num4 = num >> 2;
			num2 = num - (num4 << 2);
			for (int i = 0; i < num4; i++)
			{
				int num5 = 214013 * num3 + magic;
				num3 = 214013 * num5 + magic;
				uint num6 = (uint)(((num3 >> 16) & 0xFFFF) + (num5 & 0xFFFF0000u));
				int num7 = i << 2;
				Buffer.BlockCopy(BitConverter.GetBytes(BitConverter.ToUInt32(buf, num7) ^ num6), 0, buf, num7, 4);
			}
		}
		if (num2 > 0)
		{
			int num8 = 214013 * num3 + magic;
			int num9 = 214013 * num8 + magic;
			byte[] bytes2 = BitConverter.GetBytes((uint)((num8 & 0xFFFF0000u) + ((num9 >> 16) & 0xFFFF)));
			int num10 = num - num2;
			for (int j = 0; j < num2; j++)
			{
				buf[num10 + j] ^= bytes2[j];
			}
		}
		return num2;
	}

	private static int DecryptProtectedCore(string key, byte[] buf, uint magic)
	{
		if (string.IsNullOrEmpty(key) || buf == null || buf.Length == 0)
		{
			return 0;
		}
		if (key.Length < 4)
		{
			return 0;
		}
		int num = buf.Length;
		int num2 = num;
		uint num3 = (uint)(866031377 * key[0] + 915 * (key[3] + 915 * (key[2] + 915 * key[1])));
		if (num >= 4)
		{
			int num4 = num >> 2;
			num2 = num - (num4 << 2);
			for (int i = 0; i < num4; i++)
			{
				uint num5 = 214013 * num3 + magic;
				num3 = 214013 * num5 + magic;
				uint num6 = (num5 & 0xFFFF0000u) + (num3 >> 16);
				int num7 = i << 2;
				Buffer.BlockCopy(BitConverter.GetBytes(BitConverter.ToUInt32(buf, num7) ^ num6), 0, buf, num7, 4);
			}
		}
		if (num2 > 0)
		{
			uint num8 = 214013 * num3 + magic;
			uint num9 = 214013 * num8 + magic;
			byte[] bytes = BitConverter.GetBytes((num8 & 0xFFFF0000u) + (num9 >> 16));
			int num10 = num - num2;
			for (int j = 0; j < num2; j++)
			{
				buf[num10 + j] ^= bytes[j];
			}
		}
		return num2;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static uint Adler32(byte[] data)
	{
		uint num = 1u;
		uint num2 = 0u;
		foreach (byte b in data)
		{
			num = (num + b) % 65521;
			num2 = (num2 + num) % 65521;
		}
		return (num2 << 16) | num;
	}

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static uint ReadBigEndianUInt32(byte[] data, int offset)
	{
		return (uint)((data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3]);
	}
}
