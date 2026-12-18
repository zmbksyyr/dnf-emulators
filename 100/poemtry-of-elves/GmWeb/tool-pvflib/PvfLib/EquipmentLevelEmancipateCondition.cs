using System.Collections.Generic;

namespace PvfLib;

public sealed class EquipmentLevelEmancipateCondition
{
	public List<int> Rarities { get; set; } = new List<int>();

	public int MinimumLevel { get; set; } = -1;

	public int MaximumLevel { get; set; } = -1;
}
