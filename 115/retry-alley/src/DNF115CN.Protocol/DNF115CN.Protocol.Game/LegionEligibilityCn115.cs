using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class LegionEligibilityCn115
{
	public sealed record Entry(int Content, ushort UsedEntries, ushort[] StageRewards, int[] Order);

	public const ushort Notification = 2254;

	public static byte[] Encode(IReadOnlyList<Entry> entries)
	{
		if (entries.Count != 7 || entries.Select((Entry e) => e.Content).Distinct().Count() != 7 || entries.Any(delegate(Entry e)
		{
			int content = e.Content;
			bool flag = ((content < 101 || content > 107) ? true : false);
			return flag || e.StageRewards.Length > 6 || e.Order.Length > 6 || e.Order.Any((int i) => (i < 0 || i > 5) ? true : false);
		}))
		{
			throw new ArgumentException("Invalid personal legion eligibility extent");
		}
		byte[] array = new byte[256];
		array.AsSpan(168, 84).Fill(byte.MaxValue);
		foreach (Entry entry in entries)
		{
			int num = entry.Content - 101;
			int num2 = num * 24;
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num2), entry.UsedEntries);
			for (int num3 = 0; num3 < entry.StageRewards.Length; num3++)
			{
				BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num2 + 2 + num3 * 2), entry.StageRewards[num3]);
			}
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num2 + 16), entry.Content);
			for (int num4 = 0; num4 < entry.Order.Length; num4++)
			{
				BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(168 + num * 12 + num4 * 2), checked((short)entry.Order[num4]));
			}
		}
		return array;
	}
}
