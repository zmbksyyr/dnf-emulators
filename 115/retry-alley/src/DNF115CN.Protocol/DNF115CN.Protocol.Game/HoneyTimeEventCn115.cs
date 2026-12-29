using System;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class HoneyTimeEventCn115
{
	public sealed record State(uint TodaySeconds, uint PeriodSeconds, uint[] ClaimedCounts, ushort WeekType);

	public const ushort Notification = 1294;

	public const int Groups = 4;

	public static byte[] Build(State state)
	{
		if (state.ClaimedCounts.Length != 4 || state.WeekType > 1)
		{
			throw new ArgumentException("Invalid honey time state");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		// Client 1452EFDB0 loads a separate claim bitset for each timed tab.
		// The trailing array is the multi-track counter, not the daily tab mask.
		static uint Prefix(uint claimed) => claimed >= 32 ? uint.MaxValue : (1u << (int)claimed) - 1u;
		binaryWriter.Write(state.TodaySeconds);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(Prefix(state.ClaimedCounts[0]));
		binaryWriter.Write(state.PeriodSeconds);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(Prefix(state.ClaimedCounts[1]));
		binaryWriter.Write((byte)1);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(state.PeriodSeconds);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(0u);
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
