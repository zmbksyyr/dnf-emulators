using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class ItemUseCountsCn115
{
	public sealed record Count(uint Item, byte Used);

	public const ushort Opcode = 528;

	public static byte[] Snapshot(IReadOnlyList<Count> daily, IReadOnlyList<Count> weekly, IReadOnlyList<Count> accumulated)
	{
		IReadOnlyList<Count>[] array = new IReadOnlyList<Count>[3] { daily, weekly, accumulated };
		if (array.Any((IReadOnlyList<Count> g) => g.Count > 255 || g.Any(delegate(Count c)
		{
			uint item = c.Item;
			return (item == 0 || item == uint.MaxValue) ? true : false;
		}) || g.Select((Count c) => c.Item).Distinct().Count() != g.Count))
		{
			throw new ArgumentException("Invalid item use count group");
		}
		byte[] array2 = new byte[3 + 5 * array.Sum((IReadOnlyList<Count> g) => g.Count)];
		int num = 0;
		IReadOnlyList<Count>[] array3 = array;
		foreach (IReadOnlyList<Count> readOnlyList in array3)
		{
			array2[num++] = (byte)readOnlyList.Count;
			foreach (Count item2 in readOnlyList)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num), item2.Item);
				num += 4;
				array2[num++] = item2.Used;
			}
		}
		return array2;
	}
}
