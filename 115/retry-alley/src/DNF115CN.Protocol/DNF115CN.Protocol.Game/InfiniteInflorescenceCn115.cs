using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class InfiniteInflorescenceCn115
{
	public enum Status : uint
	{
		Fighting,
		Cleared,
		Intrusion
	}

	public sealed record Award(uint Item, int Count);

	public sealed record Info(ushort Node, byte Level, Status Status, IReadOnlyList<ushort> Next, IReadOnlyList<ushort> Path, uint ElapsedMilliseconds, IReadOnlyList<Award> Rewards);

	public const ushort MoveOpcode = 2302;

	public const ushort GiveUpOpcode = 2303;

	public const ushort InfoOpcode = 2676;

	public const ushort RewardOpcode = 2677;

	public const int InfoLength = 286;

	public const int RewardLength = 160;

	public const int NextSlots = 7;

	public const int PathSlots = 8;

	public const int RewardSlots = 20;

	public static byte[] Build(Info info)
	{
		if (info.Node == 0 || info.Level > 7 || !Enum.IsDefined(info.Status) || info.Next.Count > 7 || info.Path.Count > 8 || info.Rewards.Count > 20)
		{
			throw new ArgumentException("Invalid Infinite Inflorescence state");
		}
		byte[] array = new byte[286];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), info.Node);
		array[3] = info.Level;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), (uint)info.Status);
		for (int i = 0; i < info.Next.Count; i++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(8 + i * 2), info.Next[i]);
		}
		for (int j = 0; j < info.Path.Count; j++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(22 + j * 2), info.Path[j]);
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(58), info.ElapsedMilliseconds);
		WriteRewards(array.AsSpan(62, 160), info.Rewards);
		return array;
	}

	public static byte[] Reward(IReadOnlyList<Award> rewards)
	{
		if (rewards.Count > 20)
		{
			throw new ArgumentException("Too many Infinite Inflorescence rewards");
		}
		byte[] array = new byte[160];
		WriteRewards(array, rewards);
		return array;
	}

	private static void WriteRewards(Span<byte> target, IReadOnlyList<Award> rewards)
	{
		for (int i = 0; i < rewards.Count; i++)
		{
			if (rewards[i].Item == 0 || rewards[i].Count <= 0)
			{
				throw new ArgumentException("Invalid Infinite Inflorescence reward");
			}
			BinaryPrimitives.WriteUInt32LittleEndian(target.Slice(i * 8), rewards[i].Item);
			BinaryPrimitives.WriteInt32LittleEndian(target.Slice(i * 8 + 4), rewards[i].Count);
		}
	}

	public static ushort ParseMove(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if (length < 3 || length > 16)
		{
			throw new InvalidDataException("Invalid Infinite Inflorescence move extent");
		}
		return BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1));
	}

	public static byte[] Success()
	{
		return new byte[1] { 1 };
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[3];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
