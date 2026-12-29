using System;
using System.Collections.Generic;
using DNF115CN.Game.Protocol;
using DNF115CN.Pvf;

namespace DNF115CN.Game.SpecialDungeons;

public static class RaidRules
{
	public enum Mode
	{
		Normal,
		Hard,
		Guide,
		Squad
	}

	public sealed record Dungeon(int Id, string Type, string InitialState, string HpSymbol, int Hp, int PartyLimit, int ReturnSeconds, int RetrySeconds)
	{
		public int RetryGroup { get; set; }
	}

	public sealed record Reward(string Kind, int Index, int Weight, int Recipe, int Grade, int? Extra);

	public sealed record Rule(PvfSection[] Trigger, PvfSection[] Behavior);

	public sealed record PreyPhaseRules(int MaximumShipHp, int Drain, int DefenceFailure, int[] ArmorBoundaries, IReadOnlyDictionary<int, int> SingleRoutes, IReadOnlyDictionary<int, int> DefenceWeights)
	{
		public int[] FinalRoute { get; set; } = Array.Empty<int>();

		public IReadOnlyDictionary<int, int[]> BoardDungeons { get; set; } = new Dictionary<int, int[]>();

		public bool Allows(int area, int dungeon)
		{
			if (BoardDungeons.TryGetValue(area, out int[] value))
			{
				if (dungeon != 0)
				{
					return value.Contains(dungeon);
				}
				return true;
			}
			return false;
		}
	}

	public sealed record Phase(int Index, Dungeon[] Dungeons, Reward[] Rewards, Rule[] Rules, int RequiredClears)
	{
		public bool IsOzma { get; set; }

		public bool IsPrey { get; set; }

		public PreyPhaseRules? Prey { get; set; }

		public FiendWarRules.Variant? FiendWar { get; set; }

		public int[] BossForms { get; set; } = Array.Empty<int>();

		public bool Single { get; set; }

		public IReadOnlyDictionary<int, string> SharedBossDamage { get; set; } = new Dictionary<int, string>();

		public string? ResonanceTypeSymbol { get; set; }

		public IReadOnlyDictionary<int, string> OzmaPatternStarts { get; set; } = new Dictionary<int, string>();
	}

	public sealed record Variant(Mode Mode, int MaximumParties, Phase[] Phases)
	{
		public PvfModernRaidCatalog.EntryCost[] EntryCosts { get; set; } = Array.Empty<PvfModernRaidCatalog.EntryCost>();
	}
}
