using System;

using System.Collections.Generic;

using System.Linq;

using System.Runtime.CompilerServices;



namespace PvfLib;



public sealed class RaidEtcFile : PvfModelBase

{

	public int StartDelaySeconds

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public int PhaseBreakSeconds

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public List<int> ShieldChargeRates { get; } = new List<int>();



	public int HatcheryTotalCount

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public int HatcheryOpenCount

	{

		get;

		[CompilerGenerated]

		private set

		{

			field = value;

		}

	}



	public List<int> HatcheryDungeonIds { get; } = new List<int>();



	public List<int> ExceptCheatDungeonIds { get; } = new List<int>();



	public List<RaidEtcPhase> Phases { get; } = new List<RaidEtcPhase>();



	public List<RaidRankCondition> RankConditions { get; } = new List<RaidRankCondition>();



	public List<RaidStateReward> StateRewards { get; } = new List<RaidStateReward>();



	public static RaidEtcFile Parse(string content)

	{

		ScriptNode scriptNode = (string.IsNullOrEmpty(content) ? new ScriptNode

		{

			Tag = "ROOT"

		} : new ScriptParser().Parse(content));

		RaidEtcFile raidEtcFile = new RaidEtcFile

		{

			Root = scriptNode,

			Content = (content ?? string.Empty)

		};

		int[] array = A(scriptNode, "start delay time", raidEtcFile.Content);

		if (array.Length != 0)

		{

			raidEtcFile.StartDelaySeconds = array[0];

		}

		int[] array2 = A(scriptNode, "phase break time", raidEtcFile.Content);

		if (array2.Length != 0)

		{

			raidEtcFile.PhaseBreakSeconds = array2[0];

		}

		raidEtcFile.ShieldChargeRates.AddRange(A(scriptNode, "shield charge rate", raidEtcFile.Content));

		int[] array3 = A(scriptNode, "hatchery info", raidEtcFile.Content);

		if (array3.Length >= 2)

		{

			raidEtcFile.HatcheryTotalCount = array3[0];

			raidEtcFile.HatcheryOpenCount = array3[1];

			raidEtcFile.HatcheryDungeonIds.AddRange(array3.Skip(2));

		}

		raidEtcFile.ExceptCheatDungeonIds.AddRange(A(scriptNode, "except cheat dungeon", raidEtcFile.Content));

		List<ScriptNode> children = scriptNode.GetChildren("phase");

		if (children.Count == 0)

		{

			raidEtcFile.Phases.Add(A(scriptNode, raidEtcFile.Content));

		}

		else

		{

			foreach (ScriptNode item in children)

			{

				raidEtcFile.Phases.Add(A(item, raidEtcFile.Content));

			}

		}

		if (raidEtcFile.Phases.Count > 0)

		{

			raidEtcFile.RankConditions.AddRange(raidEtcFile.Phases[0].RankConditions);

			raidEtcFile.StateRewards.AddRange(raidEtcFile.Phases[0].StateRewards);

		}

		return raidEtcFile;

	}



	public RaidEtcPhase GetPhase(int phaseIndex)

	{

		if (phaseIndex < 0 || phaseIndex >= Phases.Count)

		{

			return null;

		}

		return Phases[phaseIndex];

	}



	public int ResolveRank(int deathCount)

	{

		return GetPhase(0)?.ResolveRank(deathCount) ?? (-1);

	}



	public int GetRewardWeight(string rewardType, int state)

	{

		return GetPhase(0)?.GetRewardWeight(rewardType, state) ?? 0;

	}



	public bool TrySelectReward(string rewardType, int state, int roll, out RaidStateReward reward)

	{

		RaidEtcPhase phase = GetPhase(0);

		if (phase != null)

		{

			return phase.TrySelectReward(rewardType, state, roll, out reward);

		}

		reward = null;

		return false;

	}



	private static RaidEtcPhase A(ScriptNode P_0, string P_1)

	{

		RaidEtcPhase raidEtcPhase = new RaidEtcPhase();

		List<ScriptNode> list = new List<ScriptNode>();

		ScriptNode child = P_0.GetChild("condition for rank");

		if (child != null)

		{

			list.AddRange(child.GetChildren("dead count"));

		}

		list.AddRange(P_0.GetChildren("dead count"));

		foreach (ScriptNode item in from scriptNode in list

			group scriptNode by scriptNode.StartIndex into source

			select source.First())

		{

			int[] array = PvfModelBase.ParseIntArray(item.GetFirstDataContent(P_1));

			if (array != null && array.Length >= 3)

			{

				raidEtcPhase.RankConditions.Add(new RaidRankCondition

				{

					MinimumDeathCount = array[0],

					MaximumDeathCount = array[1],

					Rank = array[2]

				});

			}

		}

		List<ScriptNode> list2 = new List<ScriptNode>();

		ScriptNode child2 = P_0.GetChild("clear reward item");

		if (child2 != null)

		{

			list2.AddRange(child2.GetChildren("state reward"));

		}

		list2.AddRange(P_0.GetChildren("state reward"));

		foreach (ScriptNode item2 in from scriptNode in list2

			group scriptNode by scriptNode.StartIndex into source

			select source.First())

		{

			string[] array2 = A(item2.GetFirstDataContent(P_1));

			if (array2.Length >= 5 && int.TryParse(array2[1], out var result) && int.TryParse(array2[2], out var result2) && int.TryParse(array2[3], out var result3) && int.TryParse(array2[4], out var result4))

			{

				raidEtcPhase.StateRewards.Add(new RaidStateReward

				{

					RewardType = PvfModelBase.StripBacktick(array2[0]),

					State = result,

					Weight = result2,

					ItemId = result3,

					Flags = result4

				});

			}

		}

		return raidEtcPhase;

	}



	private static string[] A(string P_0)

	{

		return (P_0 ?? string.Empty).Split(new char[4] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

	}



	private static int[] A(ScriptNode P_0, string P_1, string P_2)

	{

		ScriptNode scriptNode = P_0?.GetChild(P_1);

		int[] array;

		if (scriptNode != null)

		{

			array = PvfModelBase.ParseIntArray(scriptNode.GetFirstDataContent(P_2));

			if (array == null)

			{

				return Array.Empty<int>();

			}

		}

		else

		{

			array = Array.Empty<int>();

		}

		return array;

	}

}

