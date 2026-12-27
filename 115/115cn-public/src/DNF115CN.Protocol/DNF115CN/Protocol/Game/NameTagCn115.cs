using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class NameTagCn115
{
	public const short EquipmentSlot = 30;

	public const int EntityOffset = 9;

	public static byte[] Stats(uint item, uint expiry)
	{
		byte[] array = new byte[25];
		BinaryPrimitives.WriteUInt32LittleEndian(array, item);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), expiry);
		return array;
	}

	public static byte[] Entity(ReadOnlySpan<byte> tail, uint item, uint expiry)
	{
		CreatureWorldCn115.Read(tail);
		if (tail[8] != 0)
		{
			throw new InvalidDataException("Unsupported variable entity modifiers");
		}
		byte[] array = tail.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9), item);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), expiry);
		return array;
	}
}
