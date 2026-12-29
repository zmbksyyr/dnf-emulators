using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class SemiraidCn115
{
	public sealed record Node(int Dungeon, byte Type, byte Symbol, byte State);

	public sealed record Reward(byte Kind, int Item, int Count, uint NativeValue);

	public sealed record MemberReward(byte Seat, Reward[] Items);

	public const ushort EvildomStart = 1645;

	public const ushort EvildomState = 1659;

	public const ushort EvildomRewards = 1661;

	public const ushort ExileStart = 1817;

	public const ushort ExileCounts = 1939;

	public const ushort ExileState = 1940;

	public static byte[] State(bool exile, byte state, byte mode, int seconds, IReadOnlyList<Node> nodes, uint nativeValue = 0u)
	{
		if (seconds < 0 || nodes.Any((Node n) => n.Dungeon <= 0) || nodes.Select((Node n) => n.Dungeon).Distinct().Count() != nodes.Count || (!exile && nativeValue != 0))
		{
			throw new ArgumentException("Invalid semi-raid state");
		}
		byte[] array = new byte[checked((exile ? 14 : 10) + nodes.Count * 7)];
		array[0] = state;
		array[1] = mode;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(2), seconds);
		int num = 6;
		if (exile)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), nativeValue);
			num += 4;
		}
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num), nodes.Count);
		num += 4;
		foreach (Node node in nodes)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num), node.Dungeon);
			array[num + 4] = node.Type;
			array[num + 5] = node.Symbol;
			array[num + 6] = node.State;
			num += 7;
		}
		return array;
	}

	public static byte[] Counts(byte daily, byte weekly, byte bossRewards)
	{
		return new byte[3] { daily, weekly, bossRewards };
	}

	public static byte[] Rewards(uint milliseconds, uint counterDungeon, IReadOnlyList<MemberReward> members)
	{
		if (members.Count > 255 || members.Select((MemberReward m) => m.Seat).Distinct().Count() != members.Count || members.Any((MemberReward m) => m.Items.Length > 255 || m.Items.Any((Reward i) => i.Item <= 0 || i.Count <= 0)))
		{
			throw new ArgumentException("Invalid semi-raid rewards");
		}
		byte[] array = new byte[checked(9 + members.Sum((MemberReward m) => 2 + 13 * m.Items.Length))];
		BinaryPrimitives.WriteUInt32LittleEndian(array, milliseconds);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), counterDungeon);
		array[8] = (byte)members.Count;
		int num = 9;
		foreach (MemberReward member in members)
		{
			array[num++] = member.Seat;
			array[num++] = (byte)member.Items.Length;
			Reward[] items = member.Items;
			foreach (Reward reward in items)
			{
				array[num++] = reward.Kind;
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num), reward.Item);
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 4), reward.Count);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 8), reward.NativeValue);
				num += 12;
			}
		}
		return array;
	}
}
