using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class DevilRepairCn115
{
	public static bool IsAutomatic(ReadOnlySpan<byte> body)
	{
		if (body.Length == 16 && body[0] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1)) == ushort.MaxValue && body[3] == byte.MaxValue && BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4)) == ushort.MaxValue)
		{
			return BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6)) == 1;
		}
		return false;
	}

	public static byte[] Success(uint gold)
	{
		byte[] array = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), gold);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), ushort.MaxValue);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(8), 1);
		array[11] = byte.MaxValue;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(12), ushort.MaxValue);
		return array;
	}

	public static byte[] Failure()
	{
		return new byte[16]
		{
			0, 10, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
	}
}
