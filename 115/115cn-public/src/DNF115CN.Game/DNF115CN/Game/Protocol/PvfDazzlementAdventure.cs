using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDazzlementAdventure(PvfGameContent content, PvfDazzlementCatalog rules, PvfAdventureEnvelope envelope)
{
	private readonly PvfAdventureBuilder builder = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));

	public PvfLegacyRaidScene Build(int dungeon)
	{
		return builder.BuildDazzlement(rules.Variants[dungeon], envelope);
	}
}
