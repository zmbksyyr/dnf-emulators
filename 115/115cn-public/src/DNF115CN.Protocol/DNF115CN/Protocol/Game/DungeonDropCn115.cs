using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class DungeonDropCn115
{
	public sealed record Drop(uint Key, byte[] Core, uint Flags, ushort Owner, ushort Actor);

	public const int RowSize = 224;

	public static byte[] AbyssDeath(ushort monster, IReadOnlyList<Drop> drops)
	{
		return CompactDeath(monster, drops, boss: true);
	}

	public static byte[] CompactDeath(ushort monster, IReadOnlyList<Drop> drops, bool boss)
	{
		if (drops.Count > 255)
		{
			throw new ArgumentException("Too many abyss ground drops");
		}
		if (drops.Count == 0)
		{
			byte[] array = new byte[9];
			BinaryPrimitives.WriteUInt16LittleEndian(array, monster);
			array[8] = (boss ? ((byte)1) : ((byte)0));
			return array;
		}
		byte[] array2 = Death(monster, drops, boss, new byte[5]);
		array2[4 + 224 * drops.Count + 2] = 0;
		return array2[..^5];
	}

	public static byte[] Death(ushort monster, IReadOnlyList<Drop> drops, bool boss, ReadOnlySpan<byte> trailer)
	{
		int count = drops.Count;
		bool flag = ((count > 255 || count == 0) ? true : false);
		if (flag || trailer.Length != 5)
		{
			throw new ArgumentException("Invalid ground drop notification");
		}
		byte[] array = new byte[14 + 224 * drops.Count];
		BinaryPrimitives.WriteUInt16LittleEndian(array, monster);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), checked((ushort)drops.Count));
		int num = 4;
		foreach (Drop drop in drops)
		{
			if (drop.Key == 0 || drop.Core.Length != 212)
			{
				throw new ArgumentException("Invalid drop row");
			}
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), drop.Key);
			drop.Core.CopyTo(array, num + 4);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 216), drop.Flags);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 220), drop.Owner);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 222), drop.Actor);
			num += 224;
		}
		array[num + 2] = byte.MaxValue;
		array[num + 4] = (boss ? ((byte)1) : ((byte)0));
		trailer.CopyTo(array.AsSpan(num + 5));
		return array;
	}

	public static Drop[] ReadDeath(ReadOnlySpan<byte> body)
	{
		if (body.Length < 9)
		{
			throw new InvalidDataException("Truncated N38");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2));
		int num2 = 4 + 224 * num;
		if (num > 255 || body.Length < num2 + 5 || body.Length > num2 + 12)
		{
			throw new InvalidDataException("Unsupported N38 ground row shape");
		}
		Drop[] array = new Drop[num];
		for (int i = 0; i < num; i++)
		{
			ReadOnlySpan<byte> source = body.Slice(4 + i * 224, 224);
			array[i] = new Drop(BinaryPrimitives.ReadUInt32LittleEndian(source), source.Slice(4, 212).ToArray(), BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(216)), BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(220)), BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(222)));
		}
		return array;
	}

	public static uint? PickupKey(ReadOnlySpan<byte> body)
	{
		if (body.Length == 24)
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
			if (num != 0)
			{
				return num;
			}
		}
		return null;
	}

	public static byte[] PickupFailure(ushort error)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}

	public static byte[] ItemPickedUp(uint key, ushort actor, ushort slot, ReadOnlySpan<byte> trailer)
	{
		if (key == 0 || trailer.Length != 5)
		{
			throw new ArgumentException("Invalid pickup");
		}
		byte[] array = new byte[24];
		BinaryPrimitives.WriteUInt32LittleEndian(array, key);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4), actor);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(14), actor);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(16), slot);
		trailer.CopyTo(array.AsSpan(19));
		return array;
	}

	public static byte[] GoldPickedUp(uint key, ushort actor, uint amount, ReadOnlySpan<byte> trailer)
	{
		if (key == 0 || amount == 0 || trailer.Length != 5)
		{
			throw new ArgumentException("Invalid gold pickup");
		}
		byte[] array = new byte[64];
		BinaryPrimitives.WriteUInt32LittleEndian(array, key);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4), actor);
		array[6] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7), amount);
		array[11] = 1;
		trailer.CopyTo(array.AsSpan(55));
		return array;
	}
}
