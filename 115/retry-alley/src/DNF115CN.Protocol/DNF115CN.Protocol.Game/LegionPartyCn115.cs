using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class LegionPartyCn115
{
	public sealed record Registration(byte Mode, byte Route, int CommandContent);

	public sealed record Counter(ushort UsedEntries, ushort EntryLimit, ushort NativeWord, ushort[] NativeCounts, ushort NativeTail);

	public static Registration? Find(byte mode)
	{
		return mode switch
		{
			11 => new Registration(11, 23, 101), 
			13 => new Registration(13, 28, 102), 
			16 => new Registration(16, 36, 103), 
			24 => new Registration(24, 39, 104), 
			25 => new Registration(25, 39, 105), 
			34 => new Registration(34, 48, 106), 
			38 => new Registration(38, 91, 107), 
			_ => null, 
		};
	}

	public static byte[] EncodeCounters(byte width, IReadOnlyList<Counter> counters)
	{
		if (width > 6 || counters.Count > 4 || counters.Any((Counter r) => r.NativeCounts.Length != width))
		{
			throw new ArgumentException("Invalid CN legion member-counter extent");
		}
		byte[] array = new byte[checked(5 + counters.Count * (8 + 2 * width))];
		BinaryPrimitives.WriteInt32LittleEndian(array, counters.Count);
		array[4] = width;
		int num = 5;
		foreach (Counter counter in counters)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), counter.UsedEntries);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 2), counter.EntryLimit);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 4), counter.NativeWord);
			num += 6;
			ushort[] nativeCounts = counter.NativeCounts;
			foreach (ushort value in nativeCounts)
			{
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), value);
				num += 2;
			}
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), counter.NativeTail);
			num += 2;
		}
		return array;
	}
}
