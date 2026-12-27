using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record DungeonDropProfile(int DungeonId, int? Difficulty, bool Custom, DropPercentages Ground, DropPercentages Cards)
{
	public WisdomRewardRates? Wisdom { get; set; }

	public CosmoRewardRates? Cosmo { get; set; }

	public ArbitratorRewardRates? Arbitrator { get; set; }

	public Dictionary<int, int>? GaebolgSecurityWeights { get; set; }

	public WisdomMaterialRule[]? SpecialGroundMaterials { get; set; }

	public WisdomMaterialRule[]? SpecialClearMaterials { get; set; }

	public Dictionary<int, decimal>? GroundEquipmentItems { get; set; }

	public Dictionary<int, decimal>? CardEquipmentItems { get; set; }
}
