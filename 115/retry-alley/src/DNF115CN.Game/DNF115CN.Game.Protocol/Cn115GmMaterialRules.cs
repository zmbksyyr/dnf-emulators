using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record Cn115GmMaterialRules(WisdomMaterialRule[] Rules)
{
	public Cn115GmMaterialRules Copy()
	{
		new WisdomRewardRates(0m, 0m)
		{
			Materials = Rules
		}.Validate();
		if (Rules.Select((WisdomMaterialRule r) => r.ItemId).Distinct().Count() > 8)
		{
			throw new InvalidDataException("Too many frozen clear materials");
		}
		return new Cn115GmMaterialRules(Rules.ToArray());
	}

	public PvfContentRewardRecipe.Selection[] Roll(uint seed, string purpose)
	{
		Random random = Cn115WatcherRandomPolicy.Draw(seed, "gm-materials:" + purpose);
		return (from r in Cn115GmDropRules.Materials(Rules, random)
			group r by r.Item into g
			select new PvfContentRewardRecipe.Selection(g.Key, checked((uint)g.Sum((PvfContentRewardRecipe.Selection r) => r.Count)), null)).ToArray();
	}

	public static Cn115GmMaterialRules? Capture(DungeonDropProfile? profile)
	{
		if ((object)profile != null && profile.Custom)
		{
			WisdomMaterialRule[] specialClearMaterials = profile.SpecialClearMaterials;
			if (specialClearMaterials != null)
			{
				return new Cn115GmMaterialRules(specialClearMaterials).Copy();
			}
		}
		return null;
	}
}
