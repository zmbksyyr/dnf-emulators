using System;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class HoneyTimeEventCn115
{
	public sealed record State(uint TodaySeconds, uint PeriodSeconds, uint[] ClaimedCounts, ushort WeekType);

	public const ushort Notification = 1294;

	public const int Groups = 4;

	public static uint Mask(uint count)
	{
		if (count > 32u)
		{
			throw new ArgumentOutOfRangeException(nameof(count));
		}
		return count == 32u ? uint.MaxValue : (1u << (int)count) - 1u;
	}

	public static byte[] Build(State state)
	{
		return Build(state, ReadOnlySpan<uint>.Empty);
	}

	public static byte[] Build(State state, ReadOnlySpan<uint> claimedMasks)
	{
		if (state.ClaimedCounts.Length != Groups || Array.Exists(state.ClaimedCounts, static count => count > 32u) || state.WeekType > 1)
		{
			throw new ArgumentException("Invalid honey time state");
		}
		if (!claimedMasks.IsEmpty && claimedMasks.Length != Groups)
		{
			throw new ArgumentException("Invalid honey time claimed masks");
		}
		uint mask0 = claimedMasks.IsEmpty ? Mask(state.ClaimedCounts[0]) : claimedMasks[0];
		uint mask1 = claimedMasks.IsEmpty ? Mask(state.ClaimedCounts[1]) : claimedMasks[1];
		uint mask2 = claimedMasks.IsEmpty ? Mask(state.ClaimedCounts[2]) : claimedMasks[2];
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(state.TodaySeconds);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(mask0);
		binaryWriter.Write(state.PeriodSeconds);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(mask1);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(state.PeriodSeconds);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(mask2);
		binaryWriter.Write((byte)0);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(0u);
		uint[] claimedCounts = state.ClaimedCounts;
		foreach (uint value in claimedCounts)
		{
			binaryWriter.Write(value);
		}
		binaryWriter.Write((byte)0);
		binaryWriter.Write(state.TodaySeconds);
		binaryWriter.Write(state.WeekType);
		byte[] array = memoryStream.ToArray();
		Array.Resize(ref array, ActivityEventCn115.Align(array.Length, 8));
		return array;
	}
}
