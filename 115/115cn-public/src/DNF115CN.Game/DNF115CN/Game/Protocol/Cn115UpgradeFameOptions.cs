using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115UpgradeFameOptions
{
	public bool Enabled { get; set; } = true;

	public int AnchorLevel { get; set; } = 115;

	public Dictionary<string, double> AnchorBasis { get; set; } = new Dictionary<string, double>
	{
		["[weapon]"] = 87.0,
		["[coat]"] = 22.2,
		["[pants]"] = 22.2,
		["[shoulder]"] = 22.2,
		["[waist]"] = 22.2,
		["[shoes]"] = 22.2,
		["[amulet]"] = 22.2,
		["[wrist]"] = 22.2,
		["[ring]"] = 22.2,
		["[support]"] = 22.2,
		["[magic stone]"] = 22.2,
		["[earring]"] = 22.2
	};

	public double LevelDecay { get; set; } = 0.673;

	public int LevelNormalizeAbove { get; set; } = 110;

	public double[] UpgradeFactors { get; set; } = new double[10] { 7.0, 0.2, 9.0, 0.3, 10.0, 0.38, 11.0, 0.68, 255.0, 1.0 };

	public double ReinforceMultiplier { get; set; } = 0.9;
}
