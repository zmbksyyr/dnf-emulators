using System.Collections.Generic;

namespace PvfLib;

public sealed class UpgradeTableDefinition
{
	public string TableType { get; set; }

	public List<UpgradeTableRow> Rows { get; set; } = new List<UpgradeTableRow>();

	public List<double> TrailingValues { get; set; } = new List<double>();

	public UpgradeTableRow GetRowByTargetLevel(int targetLevel)
	{
		foreach (UpgradeTableRow row in Rows)
		{
			if (row.TargetLevel == targetLevel)
			{
				return row;
			}
		}
		return null;
	}
}
