using System;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed record ArbitratorRewardRates(decimal EquipmentPercent = 10m, decimal MaterialPercent = 100m)
{
	public WisdomMaterialRule[]? Materials { get; init; }

	public int EnergyEquipmentCount { get; init; } = 1;

	public decimal SafetyTwoPercent { get; init; } = 100m;

	public decimal SafetyThreePercent { get; init; }

	public decimal SafetyFourPercent { get; init; }

	public byte EnergyType { get; init; }

	public byte SafetyTwoType { get; init; }

	public byte SafetyThreeType { get; init; }

	public byte SafetyFourType { get; init; }

	public void Validate()
	{
		if (new byte[4] { EnergyType, SafetyTwoType, SafetyThreeType, SafetyFourType }.Any((byte t) => t == 0))
		{
			throw new ArgumentException("仲裁者表现映射必须使用当前PVF的R/SR/SSR/SSSR。");
		}
		decimal equipmentPercent = EquipmentPercent;
		bool flag = ((equipmentPercent < 0m || equipmentPercent > 100m) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			decimal materialPercent = MaterialPercent;
			bool flag3 = ((materialPercent < 0m || materialPercent > 100m) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new ArgumentException("仲裁者装备和材料概率必须在0到100之间。");
		}
		if (Materials != null)
		{
			new WisdomRewardRates(0m, 0m)
			{
				Materials = Materials
			}.Validate();
		}
		int energyEquipmentCount = EnergyEquipmentCount;
		flag2 = ((energyEquipmentCount < 0 || energyEquipmentCount > 4) ? true : false);
		flag = flag2 || new decimal[3] { SafetyTwoPercent, SafetyThreePercent, SafetyFourPercent }.Any((decimal p) => p < 0m || p > 100m);
		if (!flag)
		{
			equipmentPercent = SafetyTwoPercent + SafetyThreePercent + SafetyFourPercent;
			bool flag3 = ((equipmentPercent == 0m || equipmentPercent == 100m) ? true : false);
			flag = !flag3;
		}
		if (flag)
		{
			throw new ArgumentException("能量保底装备数量须为0到4；二/三/四有效保底权重合计须为100%或全部为0（暂停兑换，保留进度）。");
		}
	}
}
