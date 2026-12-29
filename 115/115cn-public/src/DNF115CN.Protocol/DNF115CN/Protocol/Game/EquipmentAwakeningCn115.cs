using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class EquipmentAwakeningCn115
{
	public sealed record Request(byte Opaque, byte Action, int MaterialGroup, byte Space, short Slot, uint ResultItem);

	public const ushort OpCode = 2259;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid equipment awakening request length");
		}
		return new Request(body[0], body[1], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(2)), body[6], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(7)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(9)));
	}

	public static byte Level(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Invalid equipment awakening instance");
		}
		return core[197];
	}

	public static byte[] Apply(ReadOnlySpan<byte> core, byte level, uint resultItem, bool upgrade)
	{
		Level(core);
		byte[] array = core.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), resultItem);
		array[197] = level;
		if (upgrade)
		{
			// Native FUN_144b67620 clears both journal-only (0x10) and bit 0x20 on promotion.
			array[123] &= 0xCF;
		}
		return array;
	}

	public static byte[] Success()
	{
		return new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
	}
}
