using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class CompoundItemCn115
{
	public sealed record Request(short Slot, ushort Count, int Context, int Option);

	public const ushort OpCode = 25;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body[4] != 0 || BinaryPrimitives.ReadInt32LittleEndian(body.Slice(7)) != 0)
		{
			throw new InvalidDataException("Not a backpack recipe request");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body);
		ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(5));
		if (num < 0 || num > 32767 || num2 == 0)
		{
			throw new InvalidDataException("Invalid recipe slot/count");
		}
		return new Request((short)num, num2, BinaryPrimitives.ReadInt32LittleEndian(body.Slice(7)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(11)));
	}

	public static byte[] Failure(ushort error = 19)
	{
		return new byte[3]
		{
			0,
			(byte)error,
			(byte)(error >> 8)
		};
	}

	public static byte[] Success(IReadOnlyList<byte[]> outputs)
	{
		if (outputs.Count == 0 || outputs.Count > 255 || outputs.Any((byte[] r) => r.Length != 212))
		{
			throw new InvalidDataException("Invalid compound output rows");
		}
		byte[] array = new byte[4 + outputs.Count * 213];
		array[0] = 1;
		array[2] = 1;
		array[3] = (byte)outputs.Count;
		for (int num = 0; num < outputs.Count; num++)
		{
			outputs[num].CopyTo(array, 5 + num * 213);
		}
		return array;
	}
}
