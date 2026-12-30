using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace DNF115CN.Persistence;

internal static class PngWriter
{
	private static readonly uint[] Table = BuildTable();

	public static byte[] Write(int width, int height, byte[] rgba)
	{
		using MemoryStream memoryStream = new MemoryStream();
		memoryStream.Write(new byte[8] { 137, 80, 78, 71, 13, 10, 26, 10 });
		byte[] array = new byte[13];
		BinaryPrimitives.WriteInt32BigEndian(array, width);
		BinaryPrimitives.WriteInt32BigEndian(array.AsSpan(4), height);
		array[8] = 8;
		array[9] = 6;
		Chunk(memoryStream, "IHDR"u8, array);
		byte[] array2 = new byte[(width * 4 + 1) * height];
		for (int i = 0; i < height; i++)
		{
			rgba.AsSpan(i * width * 4, width * 4).CopyTo(array2.AsSpan(i * (width * 4 + 1) + 1));
		}
		using MemoryStream memoryStream2 = new MemoryStream();
		using (ZLibStream zLibStream = new ZLibStream(memoryStream2, CompressionLevel.Optimal, leaveOpen: true))
		{
			zLibStream.Write(array2);
		}
		Chunk(memoryStream, "IDAT"u8, memoryStream2.ToArray());
		Chunk(memoryStream, "IEND"u8, default(ReadOnlySpan<byte>));
		return memoryStream.ToArray();
	}

	private static void Chunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
	{
		Span<byte> span = stackalloc byte[4];
		BinaryPrimitives.WriteInt32BigEndian(span, data.Length);
		output.Write(span);
		output.Write(type);
		output.Write(data);
		byte[] array = new byte[4];
		BinaryPrimitives.WriteUInt32BigEndian(array, Crc32(type, data));
		output.Write(array);
	}

	private static uint[] BuildTable()
	{
		uint[] array = new uint[256];
		for (uint num = 0u; num < 256; num++)
		{
			uint num2 = num;
			for (int i = 0; i < 8; i++)
			{
				num2 = (((num2 & 1) != 0) ? (0xEDB88320u ^ (num2 >> 1)) : (num2 >> 1));
			}
			array[num] = num2;
		}
		return array;
	}

	private static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
	{
		uint num = uint.MaxValue;
		ReadOnlySpan<byte> readOnlySpan = type;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			byte b = readOnlySpan[i];
			num = Table[(num ^ b) & 0xFF] ^ (num >> 8);
		}
		ReadOnlySpan<byte> readOnlySpan2 = data;
		for (int i = 0; i < readOnlySpan2.Length; i++)
		{
			byte b2 = readOnlySpan2[i];
			num = Table[(num ^ b2) & 0xFF] ^ (num >> 8);
		}
		return num ^ 0xFFFFFFFFu;
	}
}
