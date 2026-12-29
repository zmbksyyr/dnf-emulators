using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class TotalWarCn115
{
	public sealed record Cell(byte Cleared, byte Named, byte Brute, byte Hidden);

	public sealed record Region(byte Id, byte Direction, int Started, int Duration);

	public sealed record Snapshot(int State, int Substate, int RemainingSeconds, int Morale, IReadOnlyList<Cell> Cells, IReadOnlyList<Region> Regions, byte CoinsUsed, byte CoinLimit, int RetryStep, int RetryDeadline, byte NativeFc, byte NativeFd, byte NativeFe, byte NativeFf);

	public sealed record Reward(byte Seat, LegionRewardCn115.Item Item);

	public sealed record RewardGroup(byte Id, byte Additional, IReadOnlyList<Reward> Rewards);

	public const ushort StartCommand = 2065;

	public const ushort StateNotification = 2282;

	public const ushort GaugeNotification = 2283;

	public const ushort RewardNotification = 2284;

	public const int StateLength = 256;

	public const int RewardSeats = 6;

	public static bool IsStart(ReadOnlySpan<byte> body)
	{
		return body.IsEmpty;
	}

	public static byte[] StartFailure(ushort error, int reason, IReadOnlyList<int> memberReasons)
	{
		if (memberReasons.Count != 4)
		{
			throw new ArgumentException("Total War failure requires four member reasons");
		}
		byte[] array = new byte[23];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3), reason);
		for (int i = 0; i < 4; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(7 + i * 4), memberReasons[i]);
		}
		return array;
	}

	public static byte[] State(Snapshot state)
	{
		if (state.Cells.Count != 49 || state.Regions.Count != 3 || state.Regions.Select((Region r) => r.Id).Distinct().Count() != 3 || state.RemainingSeconds < 0 || state.Morale < 0 || state.RetryStep < 0 || state.RetryDeadline < 0 || state.CoinsUsed > state.CoinLimit || state.Cells.Any((Cell c) => c.Cleared > 1 || c.Named > 3 || c.Brute > 3 || c.Hidden > 3) || state.Regions.Any(delegate(Region r)
		{
			byte id = r.Id;
			return (id < 1 || id > 3) ? true : false;
		}))
		{
			throw new ArgumentException("Invalid CN Total War state");
		}
		byte[] body = new byte[256];
		Write(0, state.State);
		Write(4, state.Substate);
		Write(8, state.RemainingSeconds);
		Write(12, state.Morale);
		for (int num = 0; num < 49; num++)
		{
			Cell cell = state.Cells[num];
			int num2 = 16 + num * 4;
			body[num2] = cell.Cleared;
			body[num2 + 1] = cell.Named;
			body[num2 + 2] = cell.Brute;
			body[num2 + 3] = cell.Hidden;
		}
		for (int num3 = 0; num3 < 3; num3++)
		{
			Region region = state.Regions[num3];
			int num4 = 212 + num3 * 10;
			body[num4] = region.Id;
			body[num4 + 1] = region.Direction;
			Write(num4 + 2, region.Started);
			Write(num4 + 6, region.Duration);
		}
		body[242] = state.CoinsUsed;
		body[243] = state.CoinLimit;
		Write(244, state.RetryStep);
		Write(248, state.RetryDeadline);
		body[252] = state.NativeFc;
		body[253] = state.NativeFd;
		body[254] = state.NativeFe;
		body[255] = state.NativeFf;
		return body;
		void Write(int offset, int value)
		{
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset), value);
		}
	}

	public static byte[] Gauges(IReadOnlyList<int> values)
	{
		if (values.Count != 3 || values.Any((int v) => v < 0))
		{
			throw new ArgumentException("Invalid CN Total War gauges");
		}
		byte[] array = new byte[12];
		for (int num = 0; num < 3; num++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num * 4), values[num]);
		}
		return array;
	}

	public static byte[] Rewards(int elapsedMilliseconds, IReadOnlyList<RewardGroup> groups)
	{
		if (elapsedMilliseconds < 0 || groups.Count > 255 || groups.Select((RewardGroup g) => g.Id).Distinct().Count() != groups.Count || groups.Any((RewardGroup g) => g.Rewards.Any(delegate(Reward r)
		{
			bool flag = r.Seat >= 6;
			if (!flag)
			{
				uint id = r.Item.Id;
				bool flag2 = ((id == 0 || id == uint.MaxValue) ? true : false);
				flag = flag2;
			}
			return flag || r.Item.Count == 0 || r.Item.Metadata.Length != 21;
		}) || (from r in g.Rewards
			group r by r.Seat).Any((IGrouping<byte, Reward> s) => s.Count() > 255)))
		{
			throw new ArgumentException("Invalid CN Total War rewards");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(elapsedMilliseconds);
		binaryWriter.Write((byte)groups.Count);
		foreach (RewardGroup group in groups)
		{
			binaryWriter.Write(group.Id);
			binaryWriter.Write(group.Additional);
			int seat;
			for (seat = 0; seat < 6; seat++)
			{
				Reward[] array = group.Rewards.Where((Reward r) => r.Seat == seat).ToArray();
				binaryWriter.Write((byte)array.Length);
				Reward[] array2 = array;
				foreach (Reward reward in array2)
				{
					binaryWriter.Write(reward.Item.Id);
					binaryWriter.Write(reward.Item.Count);
					binaryWriter.Write(reward.Item.Metadata);
				}
			}
		}
		return memoryStream.ToArray();
	}
}
