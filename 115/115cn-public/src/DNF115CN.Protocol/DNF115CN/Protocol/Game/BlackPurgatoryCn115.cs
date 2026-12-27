using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class BlackPurgatoryCn115
{
	public sealed record MemberApc(ushort Owner, uint Rescue, int Used, int Total);

	public const ushort Start = 1852;

	public const ushort UseApc = 1853;

	public const ushort ResetSkills = 1854;

	public const ushort State = 1994;

	public const ushort Invasions = 1995;

	public const ushort ApcMaps = 1996;

	public const ushort Apcs = 1997;

	public const ushort Entrance = 537;

	public static byte[] EntranceRemaining(uint dungeon, byte daily, byte weekly)
	{
		if (dungeon == 0)
		{
			throw new ArgumentOutOfRangeException("dungeon");
		}
		byte[] array = new byte[6];
		BinaryPrimitives.WriteUInt32LittleEndian(array, dungeon);
		array[4] = daily;
		array[5] = weekly;
		return array;
	}

	public static byte[] Snapshot(byte state, byte reason, uint nativeValue, int elapsedSeconds, int stage, int upgrade, int buff, int coins, int used, uint clearMilliseconds, byte retreats, uint retreatMarker)
	{
		if (new int[6] { elapsedSeconds, stage, upgrade, buff, coins, used }.Any((int n) => n < 0) || used > coins)
		{
			throw new ArgumentException("Invalid Black Purgatory state");
		}
		byte[] array = new byte[39];
		array[0] = state;
		array[1] = reason;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), nativeValue);
		int num = 6;
		int[] array2 = new int[6] { elapsedSeconds, stage, upgrade, buff, coins, used };
		foreach (int value in array2)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num), value);
			num += 4;
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(30), clearMilliseconds);
		array[34] = retreats;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(35), retreatMarker);
		return array;
	}

	public static byte[] InvasionFlags(IReadOnlyList<bool> flags)
	{
		if (flags.Count != 5)
		{
			throw new ArgumentException("Native reader consumes five invasion flags");
		}
		return flags.Select((bool f) => f ? ((byte)1) : ((byte)0)).ToArray();
	}

	public static byte[] Placement(IReadOnlyDictionary<int, int> selected, IReadOnlyDictionary<int, int> fixedMaps)
	{
		if (selected.Keys.Intersect(fixedMaps.Keys).Any() || selected.Concat(fixedMaps).Any((KeyValuePair<int, int> p) => p.Key <= 0 || p.Value <= 0))
		{
			throw new ArgumentException("Invalid rescue map directory");
		}
		byte[] array = new byte[checked(8 + 8 * (selected.Count + fixedMaps.Count))];
		int num = 0;
		IReadOnlyDictionary<int, int>[] array2 = new IReadOnlyDictionary<int, int>[2] { selected, fixedMaps };
		foreach (IReadOnlyDictionary<int, int> readOnlyDictionary in array2)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num), readOnlyDictionary.Count);
			num += 4;
			foreach (KeyValuePair<int, int> item in readOnlyDictionary.OrderBy((KeyValuePair<int, int> p) => p.Key))
			{
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num), item.Key);
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 4), item.Value);
				num += 8;
			}
		}
		return array;
	}

	public static byte[] Obtained(uint rescue, ushort actor, IReadOnlyList<MemberApc> members)
	{
		if (members.Select((MemberApc m) => m.Owner).Distinct().Count() != members.Count || members.Any((MemberApc m) => m.Owner == 0 || m.Rescue == 0 || m.Used < 0 || m.Total < m.Used))
		{
			throw new ArgumentException("Invalid character APC allowances");
		}
		byte[] array = new byte[checked(10 + 14 * members.Count)];
		BinaryPrimitives.WriteUInt32LittleEndian(array, rescue);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4), actor);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(6), members.Count);
		int num = 10;
		foreach (MemberApc member in members)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), member.Owner);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 2), member.Rescue);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 6), member.Used);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 10), member.Total);
			num += 14;
		}
		return array;
	}

	public static byte[] ApcUsed(uint rescue, int used)
	{
		if (rescue == 0 || used < 0)
		{
			throw new ArgumentException("Invalid APC use response");
		}
		byte[] array = new byte[9] { 1, 0, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), rescue);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), used);
		return array;
	}

	public static byte[] SkillsReset(int used)
	{
		if (used < 0)
		{
			throw new ArgumentException("Invalid reset use response");
		}
		byte[] array = new byte[5] { 1, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), used);
		return array;
	}
}
