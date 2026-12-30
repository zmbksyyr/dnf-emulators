using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class WatcherCn115
{
	public sealed record Member(ushort Character, int Gauge);

	public sealed record Actor(uint Monster, uint Sequence, int Level, ushort Reserved = 0);

	public const ushort Progress = 2093;

	public const ushort PartyProgress = 2094;

	public const ushort BreakIn = 2095;

	public static byte[] Gauge(int value)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(value, "value");
		byte[] array = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(array, value);
		return array;
	}

	public static byte[] Sync(IReadOnlyList<Member> members)
	{
		if (members.Count > 32767 || members.Any((Member m) => m.Character == 0 || m.Gauge < 0) || members.Select((Member m) => m.Character).Distinct().Count() != members.Count)
		{
			throw new ArgumentException("Invalid Watcher progress members");
		}
		byte[] array = new byte[2 + 6 * members.Count];
		BinaryPrimitives.WriteInt16LittleEndian(array, checked((short)members.Count));
		for (int num = 0; num < members.Count; num++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2 + 6 * num), members[num].Character);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4 + 6 * num), members[num].Gauge);
		}
		return array;
	}

	public static byte[] Spawn(IReadOnlyList<Actor> actors)
	{
		if (actors.Count > 255 || actors.Any(delegate(Actor a)
		{
			bool flag = a.Monster == 0;
			if (!flag)
			{
				uint sequence = a.Sequence;
				bool flag2 = ((sequence > 65535 || sequence == 0) ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				int level = a.Level;
				bool flag2 = ((level < 1 || level > 255) ? true : false);
				flag3 = flag2;
			}
			return flag3;
		}) || actors.Select((Actor a) => a.Sequence).Distinct().Count() != actors.Count)
		{
			throw new ArgumentException("Invalid Watcher intruders");
		}
		byte[] array = new byte[1 + 14 * actors.Count];
		array[0] = checked((byte)actors.Count);
		for (int num = 0; num < actors.Count; num++)
		{
			int num2 = 1 + 14 * num;
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2), actors[num].Monster);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 4), actors[num].Sequence);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num2 + 8), actors[num].Level);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num2 + 12), actors[num].Reserved);
		}
		return array;
	}
}
