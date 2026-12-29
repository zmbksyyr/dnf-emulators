using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class GriefCn115
{
	public sealed record Reward(uint Item, uint Count);

	public const ushort ResultOpcode = 1255;

	public const ushort StateOpcode = 1291;

	public static byte[] Result(uint elapsedMilliseconds, int floor, IReadOnlyList<Reward> rewards)
	{
		bool flag = ((floor < 1 || floor > 100) ? true : false);
		if (flag || rewards.Count > 10 || rewards.Any((Reward r) => r.Item == 0 || r.Count == 0))
		{
			throw new ArgumentException("Invalid Grief result");
		}
		byte[] array = new byte[7 + 8 * rewards.Count];
		BinaryPrimitives.WriteUInt32LittleEndian(array, elapsedMilliseconds);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(4), (ushort)floor);
		array[6] = (byte)rewards.Count;
		for (int num = 0; num < rewards.Count; num++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7 + num * 8), rewards[num].Item);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(11 + num * 8), rewards[num].Count);
		}
		return array;
	}

	public static byte[] State(bool completed)
	{
		return new byte[2]
		{
			52,
			completed ? ((byte)1) : ((byte)0)
		};
	}

	public static byte[] Selection(ReadOnlySpan<byte> template, int floor)
	{
		bool flag = ((floor < 1 || floor > 100) ? true : false);
		if (flag || template.Length < 46)
		{
			throw new ArgumentException("Unsupported Grief menu shape");
		}
		int[] array = new int[7] { 11, 16, 17, 18, 28, 44, 45 };
		foreach (int index in array)
		{
			if (template[index] != 0)
			{
				throw new ArgumentException("Unsupported Grief menu lists");
			}
		}
		byte[] array2 = template.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(array2.AsSpan(42), (ushort)floor);
		return array2;
	}
}
