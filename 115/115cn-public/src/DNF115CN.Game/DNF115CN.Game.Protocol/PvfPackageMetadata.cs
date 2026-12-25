using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class PvfPackageMetadata
{
	private static readonly HashSet<string> Sections = new HashSet<string>(StringComparer.Ordinal)
	{
		"[check inven slot]", "[icon marks]", "[booster info]", "[etc]", "[stackable]", "[equipment]", "[creature]", "[emblem]", "[enchant card]", "[hide booster info]",
		"[impossible contents]", "[action usable place]", "[booster category num]", "[booster selection num]", "[booster select category]", "[booster category name]", "[avatar]", "[special avatar]", "[default select auto job and growType]", "[cera]",
		"[grow type]", "[charactor]", "[booster]", "[fatiguetime monthly delete]", "[trade limit]", "[trade only auction]", "[need material]", "[purchase limit]", "[daily purchase limit]", "[trade limit max]",
		"[buy confirm message index]", "[buy confirm input message index]", "[npc gift disallowance]", "[item category]", "[suitable job]", "[avatar package preview info]", "[item info to show together]", "[detail explain for stackable]", "[default select auto growType]", "[booster auto select second category by growtype]",
		"[usable expired item]", "[booster category name renewal]", "[default select]", "[recommend]", "[emblem list]", "[booster material]", "[booster equipment grade]"
	};

	public static string[] Unhandled(PvfConsumableRules.Rule rule)
	{
		return rule.UnhandledSections.Where((string section) => !Sections.Contains(section)).ToArray();
	}
}
