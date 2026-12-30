using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record WisdomRewardRates(decimal EpicPercent, decimal MythicPercent)
{
	public WisdomMaterialRule[] Materials { get; init; } = Array.Empty<WisdomMaterialRule>();

	public decimal WishEpicPercent { get; init; } = 25m;

	public void Validate()
	{
		bool flag = EpicPercent < 0m || MythicPercent < 0m || EpicPercent + MythicPercent > 100m;
		if (!flag)
		{
			decimal wishEpicPercent = WishEpicPercent;
			bool flag2 = ((wishEpicPercent < 0m || wishEpicPercent > 100m) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new ArgumentOutOfRangeException("EpicPercent", "Wisdom percentages must be nonnegative and total at most 100");
		}
		if (Materials == null || Materials.Any(delegate(WisdomMaterialRule rule)
		{
			bool flag3 = (object)rule == null || rule.ItemId <= 0;
			if (!flag3)
			{
				int rolls = rule.Rolls;
				bool flag4 = ((rolls < 1 || rolls > 100) ? true : false);
				flag3 = flag4;
			}
			bool flag5 = flag3;
			if (!flag5)
			{
				decimal chancePercent = rule.ChancePercent;
				bool flag4 = ((chancePercent < 0m || chancePercent > 100m) ? true : false);
				flag5 = flag4;
			}
			return flag5 || rule.CountMin < 1 || rule.CountMax < rule.CountMin || rule.CountMax > 100;
		}) || Materials.Sum((WisdomMaterialRule rule) => (long)rule.Rolls * (long)rule.CountMax) > 200)
		{
			throw new ArgumentException("Wisdom material rules must have valid chance/counts and at most 200 ground items");
		}
	}
}
