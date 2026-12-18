using System.Collections.Generic;

namespace PvfLib;

public sealed class ThreeChronicleEnchantInfo
{
	public List<int> Probabilities { get; set; } = new List<int>();

	public List<ThreeChronicleEnchantCheck> Checks { get; set; } = new List<ThreeChronicleEnchantCheck>();

	public List<ThreeChronicleSkillOption> Skills { get; set; } = new List<ThreeChronicleSkillOption>();

	public ThreeChronicleSkillOption GetSkill(int optionNo)
	{
		return Skills.Find((ThreeChronicleSkillOption P_0) => P_0.OptionNo == optionNo);
	}
}
