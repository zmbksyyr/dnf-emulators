using System.Collections.Generic;

namespace PvfLib;

public sealed class EquipmentEmancipateInfo
{
	public int Type { get; set; } = -1;

	public List<EquipmentEmancipateEntry> Inputs { get; } = new List<EquipmentEmancipateEntry>();

	public List<EquipmentEmancipateEntry> Outputs { get; } = new List<EquipmentEmancipateEntry>();
}
