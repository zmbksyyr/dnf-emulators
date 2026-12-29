using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class TutorialSpawnCn115
{
	private const int SlotOffset = 2;

	private const int EntityOffset = 6;

	private const int CodeOffset = 8;

	private const int KindOffset = 13;

	private const int TeamOffset = 17;

	private const byte CharacterKind = 5;

	private static byte[] Row(byte slot, ushort entity, uint code, byte kind, uint team)
	{
		byte[] array = new byte[22];
		array[2] = slot;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), entity);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), code);
		array[12] = 1;
		array[13] = kind;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(17), team);
		return array;
	}

	public static byte[] Monster(byte slot, ushort entity, uint code, byte rank, uint team)
	{
		return Row(slot, entity, code, rank, team);
	}

	public static byte[] Character(byte slot, ushort entity, uint code)
	{
		return Row(slot, entity, code, 5, 0u);
	}

	public static bool IsCharacter(ReadOnlySpan<byte> row)
	{
		if (row.Length == 22)
		{
			return row[13] == 5;
		}
		return false;
	}

	public static ushort Entity(ReadOnlySpan<byte> row)
	{
		return BinaryPrimitives.ReadUInt16LittleEndian(row.Slice(6));
	}
}
