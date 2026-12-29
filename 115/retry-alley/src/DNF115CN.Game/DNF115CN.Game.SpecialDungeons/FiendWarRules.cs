using System;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public static class FiendWarRules
{
	public sealed record Area(int Id, int Worldmap, int Dungeon, int LimitSeconds, int MemberMax, string StateSymbol, string InitialState, int[] Neighbours, string[] Roles);

	public sealed record BossMechanism(int Monster, int Side, int GroggyMilliseconds);

	public sealed record Variant(bool Guide, int Town, int WaitingArea, int MemberMax, int DurationSeconds, int RequiredClears, Area[] Areas, RaidRules.Reward[] Rewards, RaidRules.Rule[] Rules)
	{
		public PvfModernRaidCatalog.EntryCost[] EntryCosts { get; init; } = Array.Empty<PvfModernRaidCatalog.EntryCost>();

		public int[][] EnemyWeights { get; init; } = Array.Empty<int[]>();

		public int[][] MerchantWeights { get; init; } = Array.Empty<int[]>();

		public int[][] MerchantPositions { get; init; } = Array.Empty<int[]>();
	}
}
