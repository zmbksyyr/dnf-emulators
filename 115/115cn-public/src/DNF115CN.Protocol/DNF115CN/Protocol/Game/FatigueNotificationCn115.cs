using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class FatigueNotificationCn115
{
	public sealed record Fields(ushort A, ushort B, ushort C, ushort D, ushort E);

	public const int FieldsLength = 10;

	public static Fields ReadFields(ReadOnlySpan<byte> body)
	{
		if (body.Length != 10)
		{
			throw new InvalidDataException("115CN fatigue fields require five UInt16 values");
		}
		return new Fields(BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8)));
	}

	public static byte[] WriteFields(Fields fields)
	{
		byte[] array = new byte[10];
		BinaryPrimitives.WriteUInt16LittleEndian(array, fields.A);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), fields.B);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4), fields.C);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), fields.D);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(8), fields.E);
		return array;
	}
}
