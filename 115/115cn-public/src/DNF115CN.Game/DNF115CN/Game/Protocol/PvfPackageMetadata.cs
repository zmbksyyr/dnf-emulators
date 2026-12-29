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
		"[usable expired item]", "[booster category name renewal]", "[default select]", "[recommend]", "[emblem list]", "[booster material]", "[booster equipment grade]", "[purchase carry over]", "[check already own]", "[lottery ani type]",
		"[lottery ani info]", "[confirm to use item]", "[booster message show item]", "[recommand mark booster]", "[monster collection piece]", "[instantly open]", "[weekly delete item]", "[open confirm window on use]", "[alternative booster info]", "[oath item booster]",
		"[Rental Service]", "[bidding start price]", "[book of change package avatar preview]", "[booster category autoget from job]", "[booster recommend type]", "[booster result period restrict item]", "[category]", "[drop epic bim effect]", "[int data]", "[is private server]",
		"[set disjoint instance type]", "[string data]", "[usable datetime]", "[usable first growtype]", "[use broadcast]", "[additional effect ani]",
		"[item drop effect]", "[do not parsing for route usage file db]", "[mileage item version]", "[ignore recommand mark booster]",
		"[dont draw trade limit icon mark]", "[show reward card effect]", "[prob control log item]", "[broadcast type]", "[cooltime maintenance]", "[show booster equipment grade]",
		"[open confirm ui path]", "[booster xui path]",
		"[refund purchase item]", "[seria welcome]", "[fix upgrade]", "[only pass character]", "[force disable combobox]",
		"[possible events]", "[event id]", "[attr]", "[booster check fame table]", "[open confirm input message]",
		"[save item owner info]", "[custom item drop effect]", "[booster selection block possessed item]", "[ignore exist item check]", "[if any set item label]",
		"[sub type]", "[web download item icon index]", "[show booster equipment upgrade]", "[show booster equipment separate]", "[no limit icon at item shop]",
		"[hide icon index only show itemshop]", "[deal recommend booster]", "[able expire by em]", "[artificial god weapon upgrade]", "[add item drop fly force]",
		"[minimum fame value]", "[cerashop preview utility type]", "[booster unique item]", "[booster check event]", "[booster selection is check similar stackable type]",
		"[booster selection is check same stackable item in inventory]", "[set epic exchange instance type]", "[booster hide second category]", "[add str]", "[add category by str]",
		"[add category by index]", "[add category by index multiple]", "[extension default select auto job and growType option]", "[booster recommend check job]", "[category label info]",
		"[is booster sole equipment reward]", "[booster category check]", "[card upgrade]"
	};

	public static string[] Unhandled(PvfConsumableRules.Rule rule)
	{
		return rule.UnhandledSections.Where((string section) => !Sections.Contains(section)).ToArray();
	}
}
