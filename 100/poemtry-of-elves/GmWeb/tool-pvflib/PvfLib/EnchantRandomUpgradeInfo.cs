using System.Collections.Generic;

namespace PvfLib;

public class EnchantRandomUpgradeInfo
{
	public List<int> RarityRestrictions { get; set; } = new List<int>();

	public int SlotRestriction { get; set; } = -1;

	public int SealRestriction { get; set; } = -1;

	public List<EnchantRandomUpgradeEntry> EnchantEntries { get; set; } = new List<EnchantRandomUpgradeEntry>();
}
