using System.Collections.Generic;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Exact PVF type names with native enum evidence; unknown types remain unmapped.</summary>
public static class Cn115DungeonKinds
{
	public static int? FromPvfType(string? type) => type switch
	{
		"moon lake" => 174,
		"temple of death" => 175,
		"joongcheon normal" => 177,
		"dreamy white cloud valley" => 180,
		"dreamy solidaris" => 181,
		"azure main" => 191,
		"unshackled nightmare" => 195,
		_ => null
	};

	public static string? ReadPvfType(IReadOnlyList<PvfToken> tokens)
	{
		PvfSection[] sections = PvfTokens.Sections(tokens, quotedLabels: false)
			.Where(section => section.Name == "dungeon type").ToArray();
		return sections.Length == 1 && sections[0].Values.Count == 1
			&& !string.IsNullOrEmpty(sections[0].Values[0].Text)
			? sections[0].Values[0].Text : null;
	}
}
