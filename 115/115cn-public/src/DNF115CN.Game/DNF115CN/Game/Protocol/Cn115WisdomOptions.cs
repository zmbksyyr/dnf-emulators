using System;
using System.IO;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115WisdomOptions
{
	public WisdomRewardRates Rewards { get; set; } = new WisdomRewardRates(10m, 0.05m)
	{
		WishEpicPercent = 25m,
		Materials = new WisdomMaterialRule[2]
		{
			new WisdomMaterialRule(10313459, 1, 100m, 8, 12),
			new WisdomMaterialRule(10312874, 1, 100m, 1, 3)
		}
	};

	public string Source { get; set; } = "非官方本地智慧规则：史诗10%、神话0.05%互斥，已出史诗后按可调25%条件率选择有效祈愿，参照110US；池内权重取当前115CN PVF。2026-10-07用户确认每局智慧结晶碎片8～12个、时间引导石1～3个，数量等概率，逐件落地。";

	public string PreviewReservedHex { get; set; } = new string('0', 22);

	public void Validate()
	{
		Rewards.Validate();
		if (string.IsNullOrWhiteSpace(Source) || Convert.FromHexString(PreviewReservedHex).Length != 11)
		{
			throw new InvalidDataException("Invalid Wisdom local policy/preview envelope");
		}
	}
}
