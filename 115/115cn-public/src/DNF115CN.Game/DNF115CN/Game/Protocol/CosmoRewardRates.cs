using System;

namespace DNF115CN.Game.Protocol;

public sealed record CosmoRewardRates(decimal HarlemPercent, decimal TayberrsPercent)
{
	public WisdomMaterialRule[] Materials { get; set; } = Array.Empty<WisdomMaterialRule>();

	public decimal WishEpicPercent { get; set; } = 25m;

	public void Validate()
	{
		new WisdomRewardRates(HarlemPercent, TayberrsPercent)
		{
			Materials = Materials,
			WishEpicPercent = WishEpicPercent
		}.Validate();
	}
}
