using System;
using System.Collections.Generic;
using System.IO;

namespace Serve100.Host;

public static class LocalAradConquestRewards
{
	public const int StageFieldCount = 10;

	public const int DungeonIdSlot = 0;

	public const int DurationSecondsSlot = 1;

	public const int SceneTypeSlot = 2;

	public const int RewardItemSlot = 3;

	public const int RewardCountSlot = 4;

	public const int BonusItemSlot = 5;

	public const int BonusCountSlot = 6;

	public const int RankRewardItemSlot = 7;

	public const int UnusedSlot8 = 8;

	public const int UnusedSlot9 = 9;

	public const int RankThresholdCount = 5;

	private static readonly int[] DefaultRankTable = new int[84]
	{
		30001, 0, 128, 255, 383, 510, 30002, 0, 128, 255,
		383, 510, 30003, 0, 128, 255, 383, 510, 30004, 0,
		128, 255, 383, 510, 30005, 0, 128, 255, 383, 510,
		30006, 0, 128, 255, 383, 510, 30007, 0, 163, 325,
		488, 650, 30008, 0, 128, 255, 383, 510, 30009, 0,
		128, 255, 383, 510, 30010, 0, 128, 255, 383, 510,
		30011, 0, 128, 255, 383, 510, 30012, 0, 128, 255,
		383, 510, 30013, 0, 128, 255, 383, 510, 30014, 0,
		163, 325, 488, 650
	};

	public static IReadOnlyList<LocalConquestReward> Calculate(ReadOnlySpan<int> stageFields, int score)
	{
		return Calculate(stageFields, score, RankThresholdsFor(StageDungeonId(stageFields)));
	}

	public static IReadOnlyList<LocalConquestReward> Calculate(ReadOnlySpan<int> stageFields, int score, ReadOnlySpan<int> rankThresholds)
	{
		RequireStage(stageFields);
		int num = RankIndex(rankThresholds, score);
		List<LocalConquestReward> list = new List<LocalConquestReward>(3);
		Accumulate(list, stageFields[3], stageFields[4]);
		Accumulate(list, stageFields[5], stageFields[6]);
		if (num > 0)
		{
			Accumulate(list, stageFields[7], num);
		}
		list.Sort((LocalConquestReward left, LocalConquestReward right) => left.ItemId.CompareTo(right.ItemId));
		return list;
	}

	public static int StageDungeonId(ReadOnlySpan<int> stageFields)
	{
		RequireStage(stageFields);
		return stageFields[0];
	}

	public static int RankIndex(ReadOnlySpan<int> rankThresholds, int score)
	{
		int num = 0;
		ReadOnlySpan<int> readOnlySpan = rankThresholds;
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			int num2 = readOnlySpan[i];
			if (score >= num2)
			{
				num++;
			}
		}
		return Math.Max(0, num - 1);
	}

	public static ReadOnlySpan<int> RankThresholdsFor(int dungeonId)
	{
		ReadOnlySpan<int> readOnlySpan = DefaultRankTable;
		for (int i = 0; i + 1 + 5 <= readOnlySpan.Length; i += 6)
		{
			if (readOnlySpan[i] == dungeonId)
			{
				return readOnlySpan.Slice(i + 1, 5);
			}
		}
		throw new InvalidDataException($"Conquest rank table missing: dungeon={dungeonId}.");
	}

	public static IReadOnlyList<LocalConquestReward> IncludeHiddenReward(IReadOnlyList<LocalConquestReward> stageRewards, int hiddenRewardItem)
	{
		ArgumentNullException.ThrowIfNull(stageRewards, "stageRewards");
		if (hiddenRewardItem <= 0)
		{
			return stageRewards;
		}
		List<LocalConquestReward> list = new List<LocalConquestReward>(stageRewards.Count + 1);
		bool flag = false;
		foreach (LocalConquestReward stageReward in stageRewards)
		{
			if (stageReward.ItemId != (uint)hiddenRewardItem)
			{
				list.Add(stageReward);
				continue;
			}
			list.Add(new LocalConquestReward((uint)hiddenRewardItem, 1u));
			flag = true;
		}
		if (!flag)
		{
			list.Add(new LocalConquestReward((uint)hiddenRewardItem, 1u));
		}
		list.Sort((LocalConquestReward left, LocalConquestReward right) => left.ItemId.CompareTo(right.ItemId));
		return list;
	}

	public static int Score(int baseScore, double onlineSeconds, int maxRankPerMin, int rankPerMin)
	{
		if (onlineSeconds < 0.0)
		{
			onlineSeconds = 0.0;
		}
		double num = Math.Min(maxRankPerMin, onlineSeconds / 60.0 * (double)rankPerMin);
		return checked(baseScore + (int)num);
	}

	private static void Accumulate(List<LocalConquestReward> rewards, int itemId, int count)
	{
		if (itemId <= 0 || count <= 0)
		{
			return;
		}
		for (int i = 0; i < rewards.Count; i++)
		{
			if (rewards[i].ItemId == (uint)itemId)
			{
				rewards[i] = new LocalConquestReward((uint)itemId, (uint)count);
				return;
			}
		}
		rewards.Add(new LocalConquestReward((uint)itemId, (uint)count));
	}

	private static void RequireStage(ReadOnlySpan<int> stageFields)
	{
		if (stageFields.Length == 10)
		{
			return;
		}
		throw new ArgumentException($"Conquest stage row must be exactly {10} integers, got {stageFields.Length}; slice [dungeon info] by {10} first.", "stageFields");
	}
}
