using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record DungeonDropProfile(int DungeonId, int? Difficulty, bool Custom, DropPercentages Ground, DropPercentages Cards)
{
	public WisdomRewardRates? Wisdom { get; init; }

	public CosmoRewardRates? Cosmo { get; init; }

	public ArbitratorRewardRates? Arbitrator { get; init; }

	public Dictionary<int, int>? GaebolgSecurityWeights { get; init; }

	public WisdomMaterialRule[]? SpecialGroundMaterials { get; init; }

	public WisdomMaterialRule[]? SpecialClearMaterials { get; init; }

	public Dictionary<int, decimal>? GroundEquipmentItems { get; init; }

	public Dictionary<int, decimal>? CardEquipmentItems { get; init; }
}
