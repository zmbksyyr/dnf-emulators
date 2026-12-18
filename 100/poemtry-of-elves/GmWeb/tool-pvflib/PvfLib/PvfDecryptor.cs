using System;

using System.IO;

using System.IO.Compression;

using System.Runtime.CompilerServices;

using System.Text;



namespace PvfLib;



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

		byte[] bytes = BitConverter.GetBytes(A(data));

		if (BitConverter.IsLittleEndian)

		{

			Array.Reverse(bytes);

		}

		memoryStream.Write(bytes, 0, bytes.Length);

		return memoryStream.ToArray();

	}



	public static byte[] ZlibDecompress(byte[] compressed)

	{

		return A(compressed, null);

	}



	public static byte[] ZlibDecompress(byte[] compressed, int expectedLength)

	{

		if (expectedLength < 0)

		{

			throw new ArgumentOutOfRangeException("expectedLength");

		}

		return A(compressed, (int?)expectedLength);

	}



	private static byte[] A(byte[] P_0, int? P_1)

	{

		if (P_0 == null || P_0.Length < 6)

		{

			throw new ArgumentException("压缩数据长度不足");

		}

		if (P_0[0] != 120)

		{

			throw new ArgumentException("无效的 Zlib 头");

		}

		if (P_1.HasValue && (((P_0[0] << 8) | P_0[1]) % 31 != 0 || (P_0[1] & 0x20) != 0))

		{

			throw new InvalidDataException("PVF zlib flags are invalid or require an unsupported preset dictionary.");

		}

		uint num = A(P_0, P_0.Length - 4);

		int num2 = P_0.Length - 6;

		byte[] array2;

		using (MemoryStream stream = new MemoryStream(P_0, 2, num2))

		{

			using DeflateStream deflateStream = new DeflateStream(stream, CompressionMode.Decompress);

			using MemoryStream memoryStream = new MemoryStream(P_1.HasValue ? Math.Min(P_1.Value, 1048576) : (num2 * 4));

			if (P_1.HasValue)

			{

				byte[] array = new byte[81920];

				int num3;

				while ((num3 = deflateStream.Read(array, 0, array.Length)) != 0)

				{

					if (memoryStream.Length + num3 > P_1.Value)

					{

						throw new InvalidDataException("PVF decompression exceeds the declared section length.");

					}

					memoryStream.Write(array, 0, num3);

				}

				if (memoryStream.Length != P_1.Value)

				{

					throw new InvalidDataException("PVF decompressed section length differs from its declaration.");

				}

			}

			else

			{

				deflateStream.CopyTo(memoryStream);

			}

			array2 = memoryStream.ToArray();

		}

		uint num4 = A(array2);

		if (num != num4)

		{

			DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(26, 2);

			defaultInterpolatedStringHandler.AppendLiteral("Adler32 校验失败: 期望 0x");

			defaultInterpolatedStringHandler.AppendFormatted(num, "X8");

			defaultInterpolatedStringHandler.AppendLiteral(", 实际 0x");

			defaultInterpolatedStringHandler.AppendFormatted(num4, "X8");

			throw new InvalidDataException(defaultInterpolatedStringHandler.ToStringAndClear());

		}

		return array2;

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

		return A(key, buf, 2531011);

	}



	public static int Decrypt2(string key, byte[] buf)

	{

		return A(key, buf, 2531017);

	}



	private static int A(string P_0, byte[] P_1, int P_2)

	{

		if (string.IsNullOrEmpty(P_0) || P_1 == null || P_1.Length == 0)

		{

			return 0;

		}

		byte[] bytes = Encoding.ASCII.GetBytes(P_0);

		if (bytes.Length < 4)

		{

			return 0;

		}

		int num = P_1.Length;

		int num2 = num;

		int num3 = 1988257537 * bytes[0] + 449 * (bytes[3] + 449 * (bytes[2] + 449 * bytes[1]));

		if (num >= 4)

		{

			int num4 = num >> 2;

			num2 = num - (num4 << 2);

			for (int i = 0; i < num4; i++)

			{

				int num5 = 214013 * num3 + P_2;

				num3 = 214013 * num5 + P_2;

				uint num6 = (uint)(((num3 >> 16) & 0xFFFF) + (num5 & 0xFFFF0000u));

				int num7 = i << 2;

				Buffer.BlockCopy(BitConverter.GetBytes(BitConverter.ToUInt32(P_1, num7) ^ num6), 0, P_1, num7, 4);

			}

		}

		if (num2 > 0)

		{

			int num8 = 214013 * num3 + P_2;

			int num9 = 214013 * num8 + P_2;

			byte[] bytes2 = BitConverter.GetBytes((uint)((num8 & 0xFFFF0000u) + ((num9 >> 16) & 0xFFFF)));

			int num10 = num - num2;

			for (int j = 0; j < num2; j++)

			{

				P_1[num10 + j] ^= bytes2[j];

			}

		}

		return num2;

	}



	[MethodImpl(MethodImplOptions.AggressiveInlining)]

	private static uint A(byte[] P_0)

	{

		uint num = 1u;

		uint num2 = 0u;

		foreach (byte b in P_0)

		{

			num = (num + b) % 65521;

			num2 = (num2 + num) % 65521;

		}

		return (num2 << 16) | num;

	}



	[MethodImpl(MethodImplOptions.AggressiveInlining)]

	private static uint A(byte[] P_0, int P_1)

	{

		return (uint)((P_0[P_1] << 24) | (P_0[P_1 + 1] << 16) | (P_0[P_1 + 2] << 8) | P_0[P_1 + 3]);

	}

}

