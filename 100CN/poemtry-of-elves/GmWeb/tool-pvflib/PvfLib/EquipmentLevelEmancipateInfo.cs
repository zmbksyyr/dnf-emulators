using System.Collections.Generic;

namespace PvfLib;

public sealed class EquipmentLevelEmancipateInfo
{
	public List<EquipmentLevelEmancipateProbability> Probabilities { get; set; } = new List<EquipmentLevelEmancipateProbability>();

	public int UpgradeLevel { get; set; } = -1;

	public EquipmentLevelEmancipateCondition Condition { get; set; } = new EquipmentLevelEmancipateCondition();

	public List<int> IgnoreIndexes { get; set; } = new List<int>();
}
