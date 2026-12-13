using System.Collections.Generic;

namespace PvfLib;

public class EquipmentUpgradeTicketInfo
{
	public int TargetLevel { get; set; } = -1;

	public int SuccessRatePercent { get; set; } = -1;

	public string ApplyMode { get; set; }

	public int ApplyValue { get; set; } = -1;

	public List<int> ExtraValues { get; set; } = new List<int>();

	public int SuccessWeight
	{
		get
		{
			if (SuccessRatePercent < 0)
			{
				return -1;
			}
			return SuccessRatePercent * 1000;
		}
	}
}
