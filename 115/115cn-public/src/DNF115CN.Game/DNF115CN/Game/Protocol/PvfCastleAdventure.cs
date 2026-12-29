using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfCastleAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	public PvfCastleProfile Create(byte difficulty, Random random)
	{
		return new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildCastle(content.GetDestroyedCastle(), difficulty, random, envelope);
	}
}
