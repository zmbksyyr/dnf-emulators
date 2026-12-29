using System;
using System.IO;
using System.Linq;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public static class PvfLegionOperation
{
	private static int CloisterPotionLimit(PvfLegionCatalog.Definition rule, LegionRun run, int dungeonDefault)
	{
		if (rule.Operations[run.SelectedId].Type != 6)
		{
			return dungeonDefault;
		}
		double value = run.Offers.Single((LegionRun.Offer o) => o.Id == run.SelectedId).Value;
		if (!double.IsFinite(value) || value < 0.0 || value != Math.Truncate(value) || value > (double)dungeonDefault)
		{
			throw new InvalidDataException("Invalid Cloister reduced potion allowance");
		}
		return checked((int)value);
	}

	public static bool Succeeded(PvfLegionCatalog.Definition rule, LegionRun run)
	{
		if (rule.Name == "Ispins")
		{
			return PvfIspinsOperation.Succeeded(rule, run);
		}
		LegionRun.RunState state;
		if (rule.Name == "Venus Legion")
		{
			if (run.Content != rule.Name || run.RulesHash != rule.RulesHash || (object)run.Venus == null || !run.IsTerminalStage)
			{
				throw new InvalidDataException("Venus completion differs from its owned terminal operation");
			}
			state = run.State;
			if ((uint)(state - 5) <= 3u)
			{
				return true;
			}
			return false;
		}
		if (rule.Name == "Apocalypse")
		{
			if (!(run.Content != rule.Name) && !(run.RulesHash != rule.RulesHash))
			{
				LegionRun.ApocalypseProgress apocalypse = run.Apocalypse;
				if ((object)apocalypse != null && (apocalypse.Choice is <= 2 or 4) && run.HasValidApocalypseRoles() && run.IsTerminalStage && run.Apocalypse.PhaseMarks[run.Phase] != 0)
				{
					state = run.State;
					if ((uint)(state - 5) <= 3u)
					{
						return true;
					}
					return false;
				}
			}
			throw new InvalidDataException("Apocalypse completion differs from its owned ordinary terminal operation");
		}
		if (rule.OperationModes.Count == 0)
		{
			if (rule.Name != "ForestOfAwakeningHard" || run.Content != rule.Name || run.RulesHash != rule.RulesHash || !run.IsFixedRoute || (rule.RewardOnlyLastPhase && !run.IsTerminalStage))
			{
				throw new InvalidDataException("Fixed-route operation belongs to another rule set");
			}
			state = run.State;
			if ((uint)(state - 5) <= 3u)
			{
				return true;
			}
			return false;
		}
		Validate(rule, run);
		state = run.State;
		if ((uint)(state - 5) > 3u)
		{
			throw new InvalidDataException("Operation completion requires a defeated encounter");
		}
		PvfLegionCatalog.Operation operation = rule.Operations[run.SelectedId];
		LegionRun.Offer offer = run.Offers.Single((LegionRun.Offer o) => o.Id == run.SelectedId);
		checked
		{
			switch (rule.Name)
			{
			case "Dimension Cloister":
			{
				bool result;
				switch (operation.Type)
				{
				case 3:
					if (offer.FixedValue > 0)
					{
						result = run.ClearMilliseconds <= unchecked((long)offer.FixedValue) * 60000L;
						break;
					}
					goto default;
				case 1:
				case 2:
				case 4:
				case 5:
				case 6:
				case 8:
					result = true;
					break;
				default:
					throw new InvalidDataException("Unsupported Cloister operation type");
				}
				return result;
			}
			case "DuskyIsland":
				if (run.Difficulty == "normal")
				{
					int type = operation.Type;
					return type >= 1 && type <= 17;
				}
				break;
			case "ForestOfAwakeningNormal":
			{
				int type = operation.Type;
				bool result;
				if (unchecked((uint)(type - 1)) > 5u)
				{
					if (type != 7 || offer.FixedValue <= 0)
					{
						throw new InvalidDataException("Unsupported Forest operation type");
					}
					result = run.ClearMilliseconds <= unchecked((long)offer.FixedValue) * 60000L;
				}
				else
				{
					result = true;
				}
				return result;
			}
			}
			throw new InvalidDataException("Legion operation requires its own completion rules");
		}
	}

	public static int CoinLimit(PvfLegionCatalog.Definition rule, LegionRun run, int dungeonDefault)
	{
		if (rule.Name == "Ispins")
		{
			return PvfIspinsOperation.CoinLimit(rule, run.SelectedId, dungeonDefault);
		}
		if (rule.Name == "Venus Legion")
		{
			if (!(run.Content != rule.Name) && !(run.RulesHash != rule.RulesHash))
			{
				LegionRun.VenusProgress venus = run.Venus;
				if ((object)venus != null && (venus.Choice is <= 2 or 4) && rule.LateRules != null)
				{
					string difficulty = venus.Choice switch
					{
						0 => "normal", 
						1 => "expert", 
						4 => "match",
						_ => "master", 
					};
					int[] coinPairs = rule.LateRules.VenusOperations.Values.Single((PvfLateLegionCatalog.Operation o) => o.Difficulty == difficulty).CoinPairs;
					if (coinPairs.Length % 2 != 0)
					{
						throw new InvalidDataException("Truncated Venus native coin table");
					}
					int[][] array = coinPairs.Chunk(2).ToArray();
					if (array.Any((int[] p) =>
					{
						int num = p[0];
						return (uint)num > 1u || p[1] < 0;
					}) || array.Select((int[] p) => p[0]).Distinct().Count() != array.Length)
					{
						throw new InvalidDataException("Invalid Venus native coin table");
					}
					int[]? array2 = array.SingleOrDefault((int[] p) => p[0] == 1);
					if (array2 == null)
					{
						return 0;
					}
					return array2[1];
				}
			}
			throw new InvalidDataException("Missing owned Venus coin operation");
		}
		if (rule.Name == "Apocalypse")
		{
			if (!(run.Content != rule.Name) && !(run.RulesHash != rule.RulesHash))
			{
				LegionRun.ApocalypseProgress apocalypse = run.Apocalypse;
				if ((object)apocalypse != null && (apocalypse.Choice is <= 2 or 4) && rule.LateRules != null)
				{
					return rule.LateRules.ApocalypseCoinLimit(apocalypse.Choice, checked((sbyte)run.StageIndex));
				}
			}
			throw new InvalidDataException("Missing owned solo Apocalypse coin operation");
		}
		if (rule.OperationModes.Count == 0)
		{
			if (run.Content != rule.Name || run.RulesHash != rule.RulesHash || dungeonDefault < 0)
			{
				throw new InvalidDataException("Invalid fixed-route coin rule");
			}
			return dungeonDefault;
		}
		Validate(rule, run);
		bool flag = dungeonDefault < 0;
		if (!flag)
		{
			bool flag2;
			switch (rule.Name)
			{
			case "Dimension Cloister":
			case "DuskyIsland":
			case "ForestOfAwakeningNormal":
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid legion coin rule");
		}
		int[] coinRules = rule.Operations[run.SelectedId].CoinRules;
		if (coinRules.Length == 0)
		{
			return dungeonDefault;
		}
		if (coinRules.Length % 2 != 0)
		{
			throw new InvalidDataException("Truncated boss-specific coin table");
		}
		int[][] array3 = coinRules.Chunk(2).ToArray();
		if (array3.Any((int[] p) => p[0] < -1 || p[0] >= rule.Stages.Length || p[1] < 0) || array3.Select((int[] p) => p[0]).Distinct().Count() != array3.Length)
		{
			throw new InvalidDataException("Invalid boss-specific coin table");
		}
		int[]? array4 = array3.SingleOrDefault((int[] p) => p[0] == run.StageIndex) ?? array3.SingleOrDefault((int[] p) => p[0] == -1);
		if (array4 == null)
		{
			return dungeonDefault;
		}
		return array4[1];
	}

	public static int PotionLimit(PvfLegionCatalog.Definition rule, LegionRun run, int dungeonDefault)
	{
		if (rule.Name == "Ispins")
		{
			return PvfIspinsOperation.PotionLimit(rule, run, dungeonDefault);
		}
		if (rule.OperationModes.Count == 0)
		{
			if (run.Content != rule.Name || run.RulesHash != rule.RulesHash || dungeonDefault < 0)
			{
				throw new InvalidDataException("Invalid fixed-route potion rule");
			}
			return dungeonDefault;
		}
		Validate(rule, run);
		bool flag;
		switch (rule.Name)
		{
		case "Dimension Cloister":
		case "DuskyIsland":
		case "ForestOfAwakeningNormal":
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag || dungeonDefault < 0)
		{
			throw new InvalidDataException("Invalid legion potion rule");
		}
		if (rule.Name == "Dimension Cloister")
		{
			return CloisterPotionLimit(rule, run, dungeonDefault);
		}
		if (rule.Name == "ForestOfAwakeningNormal" && rule.Operations[run.SelectedId].Type == 6)
		{
			double value = run.Offers.Single((LegionRun.Offer o) => o.Id == run.SelectedId).Value;
			if (value < 0.0 || value != Math.Truncate(value) || value > (double)dungeonDefault)
			{
				throw new InvalidDataException("Invalid Forest reduced potion allowance");
			}
			return checked((int)value);
		}
		return dungeonDefault;
	}

	private static void Validate(PvfLegionCatalog.Definition rule, LegionRun run)
	{
		if (run.Content != rule.Name || run.RulesHash != rule.RulesHash || !rule.Operations.ContainsKey(run.SelectedId) || !run.Offers.Any((LegionRun.Offer o) => o.Id == run.SelectedId))
		{
			throw new InvalidDataException("Operation belongs to another rule set");
		}
	}
}
