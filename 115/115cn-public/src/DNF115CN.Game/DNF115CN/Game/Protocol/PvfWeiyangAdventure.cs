using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangAdventure(PvfGameContent content, PvfWeiyangCatalog catalog, PvfAdventureEnvelope envelope)
{
	private readonly PvfWeiyangCompassCatalog effects = new PvfWeiyangCompassCatalog(catalog.Rule("miangdevilpalaceinstancebuff.etc").GetProperty("tokens"));

	public QuestAdventureProfile Build(int dungeon, int maze, int characterLevel, byte[] compass, Random random)
	{
		return new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildWeiyang(catalog, effects, dungeon, maze, characterLevel, compass, random, envelope);
	}
}
