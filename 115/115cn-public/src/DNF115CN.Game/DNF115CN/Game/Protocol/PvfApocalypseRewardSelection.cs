using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public static class PvfApocalypseRewardSelection
{
	public static Cn115ContentRewards.Request[] Select(PvfLegionCatalog.Definition rule, LegionRun run, bool disconnected, Random random)
	{
		int num;
		if (!(rule.Name != "Apocalypse") && !(run.Content != rule.Name) && !(run.RulesHash != rule.RulesHash) && rule.LateRules != null)
		{
			LegionRun.ApocalypseProgress apocalypse = run.Apocalypse;
			if ((object)apocalypse != null && (apocalypse.Choice is <= 2 or 4) && run.HasValidApocalypseRoles())
			{
				num = ((!run.IsTerminalStage) ? 1 : 0);
				goto IL_0090;
			}
		}
		num = 1;
		goto IL_0090;
		IL_0090:
		bool flag = (byte)num != 0;
		if (!flag)
		{
			LegionRun.RunState state = run.State;
			bool flag2 = (uint)(state - 5) <= 3u;
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Apocalypse award lacks its owned terminal operation");
		}
		PvfLegionOperation.Succeeded(rule, run);
		int denominator = PvfSpecialFields.Integer(rule.SourceTokens, "total probability rate");
		if (denominator <= 0)
		{
			throw new InvalidDataException("Missing Apocalypse reward denominator");
		}
		PvfLateLegionCatalog.Operation operation = rule.LateRules.ApocalypseSelectedOperation(run.Apocalypse.Choice);
		List<Cn115ContentRewards.Request> result = new List<Cn115ContentRewards.Request>();
		string rewardBucket = (run.LocalMatch || run.Capture().Participants.Length == 1) ? "solo" : "party";
		IEnumerable<PvfLegionCatalog.Reward> rewardPool = disconnected
			? rule.DisconnectRewards
			: (rule.Rewards.TryGetValue(rewardBucket, out var primaryPool) && primaryPool.Any(r => r.Difficulty == run.Difficulty && r.Kind == "basic")
				? primaryPool
				: rule.Rewards["solo"]);
		foreach (IGrouping<string, PvfLegionCatalog.Reward> item in from r in rewardPool
			where r.Difficulty == run.Difficulty && r.Kind == "basic"
			group r by r.Kind)
		{
			PvfLegionCatalog.Reward[] array = item.ToArray();
			int num2 = Choose(array.Select((PvfLegionCatalog.Reward r) => r.Weight).ToArray(), denominator, random);
			if (num2 >= 0 && array[num2].Count > 0)
			{
				result.Add(checked(new Cn115ContentRewards.Request((uint)array[num2].Recipe, (uint)array[num2].Count, "basic")));
			}
		}
		Add(disconnected ? operation.DisconnectRewards : operation.Rewards);
		return result.ToArray();
		void Add(PvfLegionCatalog.CardReward[] rows)
		{
			int num3 = Choose(rows.Select((PvfLegionCatalog.CardReward r) => r.Weight).ToArray(), denominator, random);
			if (num3 >= 0)
			{
				result.Add(checked(new Cn115ContentRewards.Request((uint)rows[num3].Recipe, (uint)rows[num3].Count, "operation")));
			}
		}
	}

	private static int Choose(int[] weights, int denominator, Random random)
	{
		if (weights.Any((int w) => w < 0) || ((IEnumerable<int>)weights).Sum((Func<int, long>)((int w) => w)) > denominator)
		{
			throw new InvalidDataException("Apocalypse reward weights exceed their COS denominator");
		}
		if (weights.Length == 0)
		{
			return -1;
		}
		int num = random.Next(denominator);
		for (int num2 = 0; num2 < weights.Length; num2++)
		{
			if ((num -= weights[num2]) < 0)
			{
				return num2;
			}
		}
		return -1;
	}
}
