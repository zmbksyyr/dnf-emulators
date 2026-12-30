using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class ConquestRewardCn115
{
	public readonly record struct Remaining(uint Dungeon, byte Count);

	public const ushort Notification = 1726;

	public static byte[] Encode(IReadOnlyList<Remaining> first, IReadOnlyList<Remaining> second)
	{
		IReadOnlyList<Remaining>[] array = new IReadOnlyList<Remaining>[2] { first, second };
		foreach (IReadOnlyList<Remaining> readOnlyList in array)
		{
			if (readOnlyList.Count > 255 || readOnlyList.Any((Remaining r) => r.Dungeon == 0) || readOnlyList.Select((Remaining r) => r.Dungeon).Distinct().Count() != readOnlyList.Count)
			{
				throw new ArgumentException("Invalid complete conquest reward dictionary");
			}
		}
		byte[] array2 = new byte[2 + 5 * (first.Count + second.Count)];
		int num = 0;
		array = new IReadOnlyList<Remaining>[2] { first, second };
		foreach (IReadOnlyList<Remaining> readOnlyList2 in array)
		{
			array2[num++] = checked((byte)readOnlyList2.Count);
			foreach (Remaining item in readOnlyList2)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num), item.Dungeon);
				array2[num + 4] = item.Count;
				num += 5;
			}
		}
		return array2;
	}
}
