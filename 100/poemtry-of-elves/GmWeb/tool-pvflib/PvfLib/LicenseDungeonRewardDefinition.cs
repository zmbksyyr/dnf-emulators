using System;
using System.Collections.Generic;

namespace PvfLib;

public sealed class LicenseDungeonRewardDefinition
{
	public int LicenseLevel { get; set; }

	public IReadOnlyList<LicenseDungeonRewardItem> DungeonClearRewards { get; set; } = Array.Empty<LicenseDungeonRewardItem>();

	public IReadOnlyList<LicenseDungeonWeightedDropItem> GroupDropItems { get; set; } = Array.Empty<LicenseDungeonWeightedDropItem>();
}
