using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class EquipmentArmoryCreateCn115
{
	public sealed record Choice(short EquipmentSlot, uint Item);

	public sealed record Request(byte Opaque, int MaterialGroup, Choice[] Items);

	public const ushort OpCode = 2266;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 64)
		{
			throw new InvalidDataException("Invalid armory creation length");
		}
		List<Choice> list = new List<Choice>();
		for (short num = 0; num < 12; num++)
		{
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5 + num * 4));
			if (num2 != uint.MaxValue)
			{
				bool flag = ((num2 > int.MaxValue || num2 == 0) ? true : false);
				if (flag || num == 10)
				{
					throw new InvalidDataException("Invalid armory creation choice");
				}
				list.Add(new Choice((short)(14 + num), num2));
			}
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Empty armory creation request");
		}
		return new Request(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), list.ToArray());
	}

	public static byte[] Result(bool success, ushort error)
	{
		byte[] array = new byte[16]
		{
			success ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0
		};
		if (!success)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		}
		return array;
	}
}
