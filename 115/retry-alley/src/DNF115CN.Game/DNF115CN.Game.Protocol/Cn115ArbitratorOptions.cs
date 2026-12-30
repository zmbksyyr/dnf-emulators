using System;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ArbitratorOptions
{
	public int DisconnectSeconds { get; set; } = 300;

	public decimal? EquipmentPercent { get; set; }

	public decimal? MaterialPercent { get; set; }

	public bool UseMaterialPreviewPool { get; set; }

	public int EnergyEquipmentCount { get; set; }

	public bool UniformProgressGain { get; set; }

	public decimal[] SafetyWeights { get; set; } = new decimal[3];

	public string? Source { get; set; }

	public string PreviewReservedHex { get; set; } = new string('0', 22);

	public string PreviewSource { get; set; } = "CN115 native N1766 width; opaque fields zero, semantics unverified";

	public void Validate()
	{
		bool flag = DisconnectSeconds <= 0;
		bool flag2;
		if (!flag)
		{
			decimal? equipmentPercent = EquipmentPercent;
			if (equipmentPercent.HasValue)
			{
				decimal valueOrDefault = equipmentPercent.GetValueOrDefault();
				if (valueOrDefault < 0m || valueOrDefault > 100m)
				{
					flag2 = true;
					goto IL_0050;
				}
			}
			flag2 = false;
			goto IL_0050;
		}
		goto IL_0053;
		IL_009b:
		bool flag4;
		bool flag3 = flag4;
		if (!flag3)
		{
			int energyEquipmentCount = EnergyEquipmentCount;
			flag2 = ((energyEquipmentCount < 0 || energyEquipmentCount > 4) ? true : false);
			flag3 = flag2;
		}
		bool flag5 = flag3 || SafetyWeights.Length != 3 || SafetyWeights.Any((decimal w) => w < 0m || w > 100m);
		if (!flag5)
		{
			decimal valueOrDefault = SafetyWeights.Sum();
			flag2 = ((valueOrDefault == 0m || valueOrDefault == 100m) ? true : false);
			flag5 = !flag2;
		}
		if (flag5 || Convert.FromHexString(PreviewReservedHex).Length != 11 || string.IsNullOrWhiteSpace(PreviewSource) || ((EquipmentPercent.HasValue || MaterialPercent.HasValue || UseMaterialPreviewPool || EnergyEquipmentCount > 0 || UniformProgressGain || SafetyWeights.Sum() > 0m) && string.IsNullOrWhiteSpace(Source)))
		{
			throw new InvalidDataException("Arbitrator local policy requires bounded values and explicit provenance");
		}
		return;
		IL_0053:
		flag4 = flag;
		if (!flag4)
		{
			decimal? equipmentPercent = MaterialPercent;
			if (equipmentPercent.HasValue)
			{
				decimal valueOrDefault = equipmentPercent.GetValueOrDefault();
				if (valueOrDefault < 0m || valueOrDefault > 100m)
				{
					flag2 = true;
					goto IL_0098;
				}
			}
			flag2 = false;
			goto IL_0098;
		}
		goto IL_009b;
		IL_0098:
		flag4 = flag2;
		goto IL_009b;
		IL_0050:
		flag = flag2;
		goto IL_0053;
	}
}
