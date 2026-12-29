using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class AbyssGradeCn115
{
	public static byte[] Build(int primer, int oath)
	{
		if (!Valid(primer) || !Valid(oath))
		{
			throw new ArgumentOutOfRangeException("primer");
		}
		byte[] array = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(array, primer);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), oath);
		return array;
	}

	public static byte[] BuildBoundaryReward(int primer, int oath, int bonus = 0)
	{
		if (!Valid(primer) || !Valid(oath))
		{
			throw new ArgumentOutOfRangeException(nameof(primer));
		}
		byte[] array = new byte[12];
		BinaryPrimitives.WriteInt32LittleEndian(array, bonus);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), primer);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), oath);
		return array;
	}

	private static bool Valid(int grade)
	{
		switch (grade)
		{
		case 40:
		case 41:
		case 42:
		case 43:
		case 44:
		case 45:
		case 70:
		case 71:
			return true;
		default:
			return false;
		}
	}
}
