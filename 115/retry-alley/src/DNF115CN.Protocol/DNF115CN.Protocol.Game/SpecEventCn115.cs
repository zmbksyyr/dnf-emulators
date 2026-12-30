using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class SpecEventCn115
{
	public readonly record struct Entry(byte Spec, byte Claimed, uint Progress);

	public const ushort NewSpecAccount = 1775;

	public const ushort NewSpecCharacter = 1776;

	public const ushort DplAccount = 2103;

	public const ushort DplCharacter = 2104;

	public const ushort DplReward = 2105;

	public const ushort LightSpec = 2331;

	public const ushort TownState = 3007;

	public static byte[] NewSpec(bool character, IReadOnlyList<Entry> entries)
	{
		if (entries.Count > 255 || (character && entries.Any((Entry e) => e.Progress > 65535)))
		{
			throw new ArgumentException("Invalid new-spec list");
		}
		int num = (character ? 4 : 6);
		byte[] array = new byte[ActivityEventCn115.Align(1 + entries.Count * num, character ? 16 : 8)];
		array[0] = (byte)entries.Count;
		for (int num2 = 0; num2 < entries.Count; num2++)
		{
			Span<byte> span = array.AsSpan(1 + num2 * num);
			span[0] = entries[num2].Spec;
			span[1] = entries[num2].Claimed;
			if (character)
			{
				BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2), (ushort)entries[num2].Progress);
			}
			else
			{
				BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(2), entries[num2].Progress);
			}
		}
		return array;
	}

	public static byte[] Dpl(IReadOnlyList<Entry> entries)
	{
		if (entries.Count > 255 || entries.Any((Entry e) => e.Progress > 65535))
		{
			throw new ArgumentException("Invalid DPL spec list");
		}
		byte[] array = new byte[ActivityEventCn115.Align(1 + entries.Count * 20, 16)];
		array[0] = (byte)entries.Count;
		for (int num = 0; num < entries.Count; num++)
		{
			Span<byte> span = array.AsSpan(1 + num * 20);
			span[0] = entries[num].Spec;
			span[1] = entries[num].Claimed;
			BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(2), (ushort)entries[num].Progress);
		}
		return array;
	}

	public static byte[] DplRewardNotice()
	{
		return new byte[8];
	}

	public static byte[] Town(uint energy, int village, int block, IReadOnlyList<uint> unlocked, bool entered)
	{
		if (unlocked.Count != 4)
		{
			throw new ArgumentException("The town board keeps four village counters");
		}
		byte[] array = new byte[ActivityEventCn115.Align(33, 8)];
		BinaryPrimitives.WriteUInt32LittleEndian(array, energy);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), village);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), block);
		for (int i = 0; i < 4; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(12 + i * 4), unlocked[i]);
		}
		array[28] = (entered ? ((byte)1) : ((byte)0));
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(29), -1);
		return array;
	}

	public static byte[] Light(IReadOnlyList<Entry> entries, uint playSeconds)
	{
		if (entries.Count > 255 || entries.Any((Entry e) => (long)e.Progress > 32767L))
		{
			throw new ArgumentException("Invalid light-spec list");
		}
		byte[] array = new byte[ActivityEventCn115.Align(1 + entries.Count * 8 + 4, 8)];
		array[0] = (byte)entries.Count;
		for (int num = 0; num < entries.Count; num++)
		{
			Span<byte> span = array.AsSpan(1 + num * 8);
			span[0] = entries[num].Spec;
			BinaryPrimitives.WriteInt16LittleEndian(span.Slice(1), (short)entries[num].Progress);
			span[4] = ((entries[num].Claimed != 0) ? ((byte)1) : ((byte)0));
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1 + entries.Count * 8), playSeconds);
		return array;
	}
}
