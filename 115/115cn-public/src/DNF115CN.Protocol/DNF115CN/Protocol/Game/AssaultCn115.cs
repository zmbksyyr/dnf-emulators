using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class AssaultCn115
{
	public const ushort Progress = 1524;

	public const ushort Select = 1539;

	public static byte[] Status(byte ordinary, byte hidden, byte day, byte reserved0 = 0, byte reserved1 = 0)
	{
		if (day > 6)
		{
			throw new ArgumentOutOfRangeException("day");
		}
		return new byte[5] { ordinary, hidden, day, reserved0, reserved1 };
	}

	public static int? ParseSelection(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 4 || length == 8) ? true : false);
		if (!flag || body.Slice(4).IndexOfAnyExcept((byte)0) >= 0)
		{
			return null;
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body);
		if (num <= 0)
		{
			return null;
		}
		return num;
	}

	public static byte[] Selection(int dungeon, int kind)
	{
		if (dungeon <= 0)
		{
			throw new ArgumentOutOfRangeException("dungeon");
		}
		byte[] array = new byte[9] { 1, 0, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), dungeon);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), kind);
		return array;
	}

	public static byte[] Failure()
	{
		return new byte[3] { 0, 236, 0 };
	}
}
