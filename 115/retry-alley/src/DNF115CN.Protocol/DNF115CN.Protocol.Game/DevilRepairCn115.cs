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
		byte[] obj = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(1), gold);
		BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(6), ushort.MaxValue);
		BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(8), 1);
		obj[11] = byte.MaxValue;
		BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(12), ushort.MaxValue);
		return obj;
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
