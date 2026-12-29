using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSpiritHeavenAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	private readonly PvfAdventureBuilder builder = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));

	public SpiritHeavenScene Build(uint seed, byte difficulty)
	{
		return builder.BuildSpiritHeaven(content.GetSpiritHeaven(), seed, difficulty, envelope);
	}
}
