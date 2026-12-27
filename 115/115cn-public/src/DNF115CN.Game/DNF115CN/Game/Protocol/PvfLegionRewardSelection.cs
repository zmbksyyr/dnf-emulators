using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class PvfLegionRewardSelection
{
	public static Cn115ContentRewards.Request[] Select(PvfLegionCatalog.Definition rule, string difficulty, int memberCount, int operation, bool operationSucceeded, bool disconnected, IReadOnlySet<string> eligibleKinds, Random random)
	{
		bool flag = rule.OperationModes.Count == 0;
		if (flag && rule.Name != "ForestOfAwakeningHard")
		{
			throw new InvalidDataException("Late legion rewards require their selected operation and terminal phase rules");
		}
		bool flag2 = ((memberCount < 1 || memberCount > 4) ? true : false);
		checked
		{
			if (!flag2 && rule.Admissions.Any((PvfLegionCatalog.Admission a) => a.Difficulty == difficulty && a.Members == ((memberCount == 1) ? "solo" : "party")))
			{
				bool num;
				if (!flag)
				{
					if (!rule.OperationModes.TryGetValue(difficulty, out int[] value))
					{
						goto IL_00b4;
					}
					num = !value.Contains(operation);
				}
				else
				{
					num = operation != 0;
				}
				if (!num)
				{
					int num2 = PvfSpecialFields.Integer(rule.SourceTokens, "total probability rate");
					if (num2 <= 0)
					{
						throw new InvalidDataException("Missing legion reward probability denominator");
					}
					string name = rule.Name;
					flag2 = ((name == "ForestOfAwakeningNormal" || name == "ForestOfAwakeningHard") ? true : false);
					bool flag3 = flag2;
					PvfLegionCatalog.Reward[] source = (disconnected ? rule.DisconnectRewards : rule.Rewards[(flag3 || memberCount > 1) ? "party" : "solo"]);
					List<Cn115ContentRewards.Request> list = new List<Cn115ContentRewards.Request>();
					foreach (IGrouping<string, PvfLegionCatalog.Reward> item in from r in source
						where r.Difficulty == difficulty && eligibleKinds.Contains(r.Kind)
						group r by r.Kind)
					{
						PvfLegionCatalog.Reward[] array = item.ToArray();
						int num3 = Choose(array.Select((PvfLegionCatalog.Reward r) => r.Weight).ToArray(), num2, random);
						if (num3 >= 0 && array[num3].Count > 0)
						{
							list.Add(new Cn115ContentRewards.Request((uint)array[num3].Recipe, (uint)array[num3].Count, item.Key));
						}
					}
					if (operationSucceeded && !flag)
					{
						PvfLegionCatalog.Operation operation2 = rule.Operations[operation];
						PvfLegionCatalog.CardReward[] array2 = (disconnected ? operation2.DisconnectRewards : operation2.Rewards).Where((PvfLegionCatalog.CardReward r) => r.Difficulty == difficulty).ToArray();
						int num4 = Choose(array2.Select((PvfLegionCatalog.CardReward r) => r.Weight).ToArray(), num2, random);
						if (num4 >= 0)
						{
							list.Add(new Cn115ContentRewards.Request((uint)array2[num4].Recipe, (uint)array2[num4].Count, "operation"));
						}
					}
					return list.ToArray();
				}
			}
			goto IL_00b4;
		}
		IL_00b4:
		throw new InvalidDataException("Invalid legion reward difficulty or operation");
	}

	private static int Choose(IReadOnlyList<int> weights, int denominator, Random random)
	{
		if (weights.Any((int w) => w < 0) || ((IEnumerable<int>)weights).Sum((Func<int, long>)((int w) => w)) > denominator)
		{
			throw new InvalidDataException("Legion reward weights exceed their declared denominator");
		}
		if (weights.Count == 0)
		{
			return -1;
		}
		int num = random.Next(denominator);
		for (int num2 = 0; num2 < weights.Count; num2++)
		{
			if ((num -= weights[num2]) < 0)
			{
				return num2;
			}
		}
		return -1;
	}
}
