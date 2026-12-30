using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfGriefAdventure(PvfGameContent content, PvfGriefCatalog rules, PvfAdventureEnvelope envelope)
{
	private readonly PvfAdventureBuilder builder = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));

	public PvfLegacyRaidScene Build(int floor)
	{
		return builder.BuildGrief(rules.Floors[floor], envelope);
	}
}
