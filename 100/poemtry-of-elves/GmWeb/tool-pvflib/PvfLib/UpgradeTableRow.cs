using System;

namespace PvfLib;

public sealed class UpgradeTableRow
{
	public string TableType { get; set; }

	public int RowIndex { get; set; }

	public double[] Values { get; set; } = Array.Empty<double>();

	public int TargetLevel => RowIndex + 1;

	public double BaseGrowValue => GetValue(0);

	public int FailureWeight => GetInt(7);

	public int DerivedSuccessWeight => Math.Max(0, 100000 - FailureWeight);

	public int PenaltyType => GetInt(8);

	public int PenaltyValue => GetInt(9);

	public int MaterialItemId => GetInt(10);

	public int MaterialCount => GetInt(11);

	public double GetValue(int index)
	{
		if (Values == null || index < 0 || index >= Values.Length)
		{
			return 0.0;
		}
		return Values[index];
	}

	public int GetInt(int index)
	{
		return Convert.ToInt32(Math.Round(GetValue(index), MidpointRounding.AwayFromZero));
	}
}
