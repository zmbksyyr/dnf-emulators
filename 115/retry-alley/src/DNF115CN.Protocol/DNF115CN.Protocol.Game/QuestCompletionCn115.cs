using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class QuestCompletionCn115
{
	public sealed record Reward(ushort Slot, uint Item, byte[] State);

	public sealed record Reply(ushort Quest, uint Experience, byte Unknown, Reward[] Rewards, byte[] Trailer, byte Type = 3);

	public static byte[] BuildProgress(IReadOnlyList<(ushort Quest, uint Remaining)> quests)
	{
		if (quests.Any(delegate((ushort Quest, uint Remaining) q)
		{
			var (num2, _) = q;
			return (num2 == 0 || num2 == ushort.MaxValue) ? true : false;
		}) || quests.Select(((ushort Quest, uint Remaining) q) => q.Quest).Distinct().Count() != quests.Count)
		{
			throw new ArgumentException("Invalid active quest identities");
		}
		byte[] array;
		checked
		{
			array = new byte[10 + 6 * quests.Count];
			BinaryPrimitives.WriteUInt16LittleEndian(array, (ushort)quests.Count);
		}
		for (int num = 0; num < quests.Count; num++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2 + 6 * num), quests[num].Quest);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4 + 6 * num), quests[num].Remaining);
		}
		return array;
	}

	public static Reply Parse(byte[] plain)
	{
		bool flag = plain.Length < 16 || plain[0] != 1;
		if (!flag)
		{
			byte b = plain[3];
			bool flag2 = (((uint)(b - 3) <= 1u || b == 103) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Unsupported quest finish response");
		}
		byte b2 = plain[9];
		int num = 10 + b2 * 19;
		if (plain.Length != (num + 5 + 7) / 8 * 8 || ((ReadOnlySpan<byte>)plain.AsSpan(num + 5)).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid quest finish boundaries");
		}
		Reward[] array = new Reward[b2];
		for (int i = 0; i < b2; i++)
		{
			Span<byte> span = plain.AsSpan(10 + i * 19, 19);
			array[i] = new Reward(BinaryPrimitives.ReadUInt16LittleEndian(span), BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(2)), span.Slice(6).ToArray());
		}
		return new Reply(BinaryPrimitives.ReadUInt16LittleEndian(plain.AsSpan(1)), BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(4)), plain[8], array, plain.AsSpan(num, 5).ToArray(), plain[3]);
	}

	public static byte[] Build(Reply reply)
	{
		byte type = reply.Type;
		bool flag = (((uint)(type - 3) <= 1u || type == 103) ? true : false);
		bool flag2 = !flag;
		if (!flag2)
		{
			ushort quest = reply.Quest;
			bool flag3 = ((quest == 0 || quest == ushort.MaxValue) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || reply.Rewards.Length > 255 || reply.Trailer.Length != 5 || reply.Rewards.Any((Reward r) => r.State.Length != 13))
		{
			throw new ArgumentException("Invalid CN115 quest finish fields");
		}
		int num = 10 + reply.Rewards.Length * 19;
		byte[] array = new byte[(num + 5 + 7) / 8 * 8];
		array[0] = 1;
		array[3] = reply.Type;
		array[8] = reply.Unknown;
		array[9] = (byte)reply.Rewards.Length;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), reply.Quest);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), reply.Experience);
		for (int num2 = 0; num2 < reply.Rewards.Length; num2++)
		{
			Span<byte> destination = array.AsSpan(10 + num2 * 19, 19);
			Reward reward = reply.Rewards[num2];
			BinaryPrimitives.WriteUInt16LittleEndian(destination, reward.Slot);
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(2), reward.Item);
			reward.State.CopyTo(destination.Slice(6));
		}
		reply.Trailer.CopyTo(array, num);
		return array;
	}

	public static uint[] ParseCompleted(byte[] plain)
	{
		if (plain.Length < 4)
		{
			throw new InvalidDataException("Missing completed quest count");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(plain);
		if (num != (plain.Length - 4) / 4 || (plain.Length - 4) % 4 != 0)
		{
			throw new InvalidDataException("Invalid completed quest count");
		}
		return (from i in Enumerable.Range(0, checked((int)num))
			select BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(4 + i * 4))).ToArray();
	}

	public static byte[] BuildCompleted(IReadOnlyList<uint> quests)
	{
		byte[] array;
		checked
		{
			array = new byte[4 + quests.Count * 4];
			BinaryPrimitives.WriteUInt32LittleEndian(array, (uint)quests.Count);
		}
		for (int i = 0; i < quests.Count; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4 + i * 4), quests[i]);
		}
		return array;
	}
}
