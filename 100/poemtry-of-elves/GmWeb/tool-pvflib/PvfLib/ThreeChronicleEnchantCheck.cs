using System.Collections.Generic;

namespace PvfLib;

public sealed class ThreeChronicleEnchantCheck
{
	public List<int> Values { get; set; } = new List<int>();

	public string EquipmentType { get; set; }

	public List<ThreeChronicleSkillOption> Skills { get; set; } = new List<ThreeChronicleSkillOption>();
}
