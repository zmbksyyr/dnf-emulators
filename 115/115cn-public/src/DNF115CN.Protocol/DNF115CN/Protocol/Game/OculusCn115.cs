using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class OculusCn115
{
	public sealed record Cell(byte X, byte Y, byte Type, int Monster, bool Cleared);

	public const ushort Start = 1737;

	public const ushort Entrance = 1761;

	public const ushort Grid = 1762;

	public const ushort State = 1763;

	public static byte[] EntranceInfo(IReadOnlyList<int> dailyUsed, IReadOnlyList<int> weeklyUsed, ReadOnlySpan<byte> nativeAdditionalCounters, byte guideImage)
	{
		if (dailyUsed.Count != 8 || weeklyUsed.Count != 8 || nativeAdditionalCounters.Length != 8 || dailyUsed.Concat(weeklyUsed).Any((int n) => (n < 0 || n > 127) ? true : false))
		{
			throw new ArgumentException("Invalid Oculus used counters");
		}
		byte[] array = new byte[24];
		for (int num = 0; num < 8; num++)
		{
			array[num] = (byte)dailyUsed[num];
			array[8 + num] = (byte)weeklyUsed[num];
		}
		nativeAdditionalCounters.CopyTo(array.AsSpan(16));
		return EntranceInfo(array, guideImage);
	}

	public static byte[] EntranceInfo(ReadOnlySpan<byte> nativeCounters, byte guideImage)
	{
		if (nativeCounters.Length != 24)
		{
			throw new ArgumentException("Current Oculus entrance has 24 counter bytes");
		}
		byte[] array = new byte[25];
		nativeCounters.CopyTo(array);
		array[24] = guideImage;
		return array;
	}

	public static byte[] GridInfo(IReadOnlyList<Cell> cells)
	{
		if (cells.Any((Cell c) => c.X >= 10 || c.Y >= 6 || c.Type > 5 || c.Monster < 0) || cells.Select((Cell c) => (X: c.X, Y: c.Y)).Distinct().Count() != cells.Count)
		{
			throw new ArgumentException("Invalid Oculus cells");
		}
		byte[] array = new byte[360];
		foreach (Cell cell in cells)
		{
			int num = (cell.Y * 10 + cell.X) * 6;
			array[num] = cell.Type;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 1), cell.Monster);
			array[num + 5] = (cell.Cleared ? ((byte)1) : ((byte)0));
		}
		return array;
	}

	public static byte[] StateInfo(uint state, uint reason, byte prayer, byte coins, byte used, uint milliseconds)
	{
		byte[] array = new byte[15];
		BinaryPrimitives.WriteUInt32LittleEndian(array, state);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), reason);
		array[8] = prayer;
		array[9] = coins;
		array[10] = used;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(11), milliseconds);
		return array;
	}
}
