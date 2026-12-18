using System;

namespace PvfLib;

public sealed class UpgradeMachineFrameRate
{
	public int UpgradeLevel { get; set; }

	public double[] Values { get; set; } = Array.Empty<double>();
}
