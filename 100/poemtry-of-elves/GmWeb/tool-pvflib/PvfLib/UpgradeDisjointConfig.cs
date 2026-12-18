using System;
using System.Collections.Generic;

namespace PvfLib;

public sealed class UpgradeDisjointConfig
{
	public int DisjointBonusItemId { get; set; } = -1;

	public int EquipLevelConst { get; set; } = -1;

	public Dictionary<string, double> UpgradeFailedBonusWeightByRarity { get; set; } = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

	public int UpgradeConstForBonusItemCount { get; set; } = -1;

	public Dictionary<string, int> CorrectionGradeByRarity { get; set; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
}
