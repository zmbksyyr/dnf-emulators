using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class PreyCn115
{
	public sealed record Mark(int Operation, int Party, int Area);

	public const ushort Order = 1635;

	public const ushort Event = 1583;

	public static Mark ParseMark(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid Prey mark length");
		}
		Mark mark = new Mark(BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8)));
		int operation = mark.Operation;
		bool flag = (uint)(operation - 1) <= 1u;
		bool flag2 = !flag || mark.Party < 0;
		if (!flag2)
		{
			bool flag4;
			if (mark.Operation == 1)
			{
				int area = mark.Area;
				bool flag3 = ((area < 301 || area > 320) ? true : false);
				flag4 = flag3;
			}
			else
			{
				flag4 = mark.Area != 0;
			}
			flag2 = flag4;
		}
		if (flag2)
		{
			throw new InvalidDataException("Invalid Prey mark");
		}
		return mark;
	}

	public static byte[] EncodeMark(Mark mark)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteInt32LittleEndian(array, 4);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), mark.Operation);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), mark.Party);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(12), mark.Area);
		return array;
	}

	public static byte DungeonState(string state)
	{
		return state switch
		{
			"open" => (byte)0, 
			"close" => (byte)1, 
			"hide" => (byte)2, 
			"clear" => (byte)3, 
			_ => throw new InvalidDataException("Unknown Prey dungeon state"), 
		};
	}
}
