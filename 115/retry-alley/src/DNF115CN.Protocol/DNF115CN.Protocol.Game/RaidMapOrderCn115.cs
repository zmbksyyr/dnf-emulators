using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class RaidMapOrderCn115
{
	public readonly record struct Order(int Operation, int Slot, int Target);

	public const ushort Command = 1635;

	public const ushort Notification = 1778;

	public static bool Supports(int raid)
	{
		if ((uint)(raid - 6) <= 2u || (uint)(raid - 11) <= 1u)
		{
			return true;
		}
		return false;
	}

	public static Order Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid raid map order body");
		}
		return new Order(BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8)));
	}

	public static byte[] Encode(int raid, Order order)
	{
		if (!Supports(raid))
		{
			throw new InvalidDataException("Unsupported raid map order dialect");
		}
		byte[] array = new byte[25];
		array[0] = checked((byte)raid);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), 1);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), order.Operation);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9), order.Slot);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(13), order.Target);
		return array;
	}
}
