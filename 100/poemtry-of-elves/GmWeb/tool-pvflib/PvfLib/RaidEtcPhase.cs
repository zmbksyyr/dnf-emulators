using System;
using System.Collections.Generic;
using System.Linq;

namespace PvfLib;

public sealed class RaidEtcPhase
{
	public List<RaidRankCondition> RankConditions { get; } = new List<RaidRankCondition>();

	public List<RaidStateReward> StateRewards { get; } = new List<RaidStateReward>();

	public int ResolveRank(int deathCount)
	{
		foreach (RaidRankCondition item in RankConditions.OrderBy((RaidRankCondition P_0) => P_0.MinimumDeathCount))
		{
			if (deathCount >= item.MinimumDeathCount && deathCount <= item.MaximumDeathCount)
			{
				return item.Rank;
			}
		}
		if (RankConditions.Count == 0)
		{
			return -1;
		}
		if (deathCount < RankConditions.Min((RaidRankCondition P_0) => P_0.MinimumDeathCount))
		{
			return RankConditions.OrderBy((RaidRankCondition P_0) => P_0.MinimumDeathCount).First().Rank;
		}
		return RankConditions.OrderByDescending((RaidRankCondition P_0) => P_0.MaximumDeathCount).First().Rank;
	}

	public int GetRewardWeight(string rewardType, int state)
	{
		return A(rewardType, state).Sum((RaidStateReward P_0) => Math.Max(0, P_0.Weight));
	}

	public bool TrySelectReward(string rewardType, int state, int roll, out RaidStateReward reward)
	{
		reward = null;
		List<RaidStateReward> list = A(rewardType, state);
		int num = list.Sum((RaidStateReward P_0) => Math.Max(0, P_0.Weight));
		if (roll < 0 || roll >= num)
		{
			return false;
		}
		foreach (RaidStateReward item in list)
		{
			roll -= Math.Max(0, item.Weight);
			if (roll < 0)
			{
				reward = item;
				return true;
			}
		}
		return false;
	}

	private List<RaidStateReward> A(string P_0, int P_1)
	{
		List<RaidStateReward> source = StateRewards.Where((RaidStateReward raidStateReward) => string.Equals(raidStateReward.RewardType, P_0, StringComparison.OrdinalIgnoreCase) && raidStateReward.Weight > 0).ToList();
		List<RaidStateReward> list = source.Where((RaidStateReward raidStateReward) => raidStateReward.State == P_1).ToList();
		if (list.Count <= 0)
		{
			return source.Where((RaidStateReward raidStateReward) => raidStateReward.State == -1).ToList();
		}
		return list;
	}
}
