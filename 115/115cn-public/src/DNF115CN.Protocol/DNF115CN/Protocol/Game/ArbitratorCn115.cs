using System;
using System.Buffers.Binary;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class ArbitratorCn115
{
	public const ushort ProgressOpcode = 2436;

	public const int GaugeAction = 356;

	public const ushort PreparedDropOpcode = 1766;

	public static byte[] EntryInfo(byte[] envelope, byte x, byte y)
	{
		if (envelope.Length != 64 || envelope[13] != 0)
		{
			throw new ArgumentException("Unsupported CN dungeon-info envelope");
		}
		byte[] array = envelope.ToArray();
		array[10] = x;
		array[11] = y;
		array[12] = 0;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(14), 1);
		return array;
	}

	public static byte[] PreparedDrop(byte rarity, ReadOnlySpan<byte> reserved)
	{
		if (rarity > 72 || reserved.Length != 11)
		{
			throw new ArgumentException("Invalid native hell preview");
		}
		byte[] array = new byte[13];
		array[0] = (array[1] = rarity);
		reserved.CopyTo(array.AsSpan(2));
		return array;
	}

	public static byte[] Progress(int gauge, int safety)
	{
		if (gauge < 0 || safety < 0)
		{
			throw new ArgumentOutOfRangeException("gauge");
		}
		byte[] array = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(array, gauge);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), safety);
		return array;
	}

	public static byte[] HellActor(ushort order, uint slot, ushort entity, uint monster, byte level)
	{
		if (order == 0 || entity == 0 || monster == 0 || level == 0)
		{
			throw new ArgumentOutOfRangeException("order");
		}
		byte[] array = new byte[22];
		BinaryPrimitives.WriteUInt16LittleEndian(array, order);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), slot);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), entity);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), monster);
		array[12] = level;
		array[15] = 1;
		array[16] = byte.MaxValue;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(17), 100u);
		return array;
	}
}
