using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class LegionRewardCn115
{
	public sealed record Item(uint Id, uint Count, byte[] Metadata, ushort Highlight = 0, uint NativeValue = 0u);

	public sealed record Row(byte Seat, byte Slot, Item Reward);

	public sealed record AdditionalRow(byte Seat, byte Slot, Item Reward, int NativeKind);

	public const ushort BaseNotification = 2252;

	public const ushort CompletionNotification = 2253;

	public const int BaseLength = 8412;

	public const int CompletionLength = 2405;

	public const int BaseSlots = 14;

	public const int AdditionalSlots = 35;

	public const int OperationSlots = 15;

	public static ReadOnlySpan<byte> PlainBaseSlots => new byte[4] { 0, 1, 6, 10 };

	public static Item FromInstance(uint id, uint count, ReadOnlySpan<byte> core, ushort highlight = 0)
	{
		bool flag = core.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(core.Slice(2)) != id;
		if (!flag)
		{
			bool flag2 = ((id == 0 || id == uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag || count == 0)
		{
			throw new InvalidDataException("Legion reward instance identity mismatch");
		}
		return new Item(id, count, core.Slice(154, 21).ToArray(), highlight);
	}

	public static byte[] Base(long elapsedMilliseconds, IReadOnlyList<Row> rewards, IReadOnlyList<AdditionalRow> additional, ReadOnlySpan<byte> seatFlags)
	{
		if (elapsedMilliseconds < 0 || seatFlags.Length != 4)
		{
			throw new ArgumentException("Invalid legion reward timing or seats");
		}
		ValidateRows(rewards, 14);
		if (additional.Any((AdditionalRow r) => r.Seat > 3 || r.Slot >= 35) || additional.Select((AdditionalRow r) => (Seat: r.Seat, Slot: r.Slot)).Distinct().Count() != additional.Count)
		{
			throw new ArgumentException("Invalid additional legion reward positions");
		}
		byte[] array = new byte[8412];
		foreach (Row reward in rewards)
		{
			WriteItem(array.AsSpan((reward.Seat * 14 + reward.Slot) * 40, 40), reward.Reward);
		}
		foreach (AdditionalRow item in additional)
		{
			Span<byte> span = array.AsSpan(2240 + (item.Seat * 35 + item.Slot) * 44, 44);
			WriteItem(span.Slice(0, 40), item.Reward);
			BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40), item.NativeKind);
		}
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(8400), elapsedMilliseconds);
		seatFlags.CopyTo(array.AsSpan(8408));
		return array;
	}

	public static byte[] Complete(IReadOnlyList<Row> operationRewards, ReadOnlySpan<byte> seatFlags, bool complete = true)
	{
		if (seatFlags.Length != 4)
		{
			throw new ArgumentException("Invalid legion completion seats");
		}
		ValidateRows(operationRewards, 15);
		byte[] array = new byte[2405];
		array[0] = (complete ? ((byte)1) : ((byte)0));
		foreach (Row operationReward in operationRewards)
		{
			WriteItem(array.AsSpan(1 + (operationReward.Seat * 15 + operationReward.Slot) * 40, 40), operationReward.Reward);
		}
		seatFlags.CopyTo(array.AsSpan(2401));
		return array;
	}

	private static void ValidateRows(IReadOnlyList<Row> rows, int slots)
	{
		if (rows.Any((Row r) => r.Seat > 3 || r.Slot >= slots) || rows.Select((Row r) => (Seat: r.Seat, Slot: r.Slot)).Distinct().Count() != rows.Count)
		{
			throw new ArgumentException("Invalid legion reward positions");
		}
	}

	private static void WriteItem(Span<byte> row, Item reward)
	{
		uint id = reward.Id;
		bool flag = ((id == 0 || id == uint.MaxValue) ? true : false);
		if (flag || reward.Count == 0 || reward.Metadata.Length != 21)
		{
			throw new ArgumentException("Invalid compact legion reward");
		}
		BinaryPrimitives.WriteUInt32LittleEndian(row, reward.Id);
		BinaryPrimitives.WriteUInt32LittleEndian(row.Slice(4), reward.Count);
		BinaryPrimitives.WriteUInt32LittleEndian(row.Slice(8), reward.NativeValue);
		BinaryPrimitives.WriteUInt16LittleEndian(row.Slice(12), reward.Highlight);
		reward.Metadata.CopyTo(row.Slice(14));
	}
}
