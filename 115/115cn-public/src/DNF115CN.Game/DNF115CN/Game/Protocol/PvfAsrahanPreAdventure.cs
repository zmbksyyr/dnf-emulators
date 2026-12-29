using System.Collections.Generic;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAsrahanPreAdventure(PvfGameContent content, PvfAsrahanPreCatalog rules, PvfAdventureEnvelope envelope)
{
	public PvfLegacyRaidScene Build(AsrahanPrePlan plan)
	{
		return new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildAsrahanPre(rules, plan, envelope);
	}
}
