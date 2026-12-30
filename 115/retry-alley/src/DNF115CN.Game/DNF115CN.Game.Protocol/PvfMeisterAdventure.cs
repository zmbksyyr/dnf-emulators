using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfMeisterAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	private readonly Dictionary<(int Phase, byte Difficulty), PvfMeisterPhaseProfile> phases = new Dictionary<(int, byte), PvfMeisterPhaseProfile>();

	public PvfMeisterPhaseProfile Phase(int phase, byte difficulty)
	{
		if (phases.TryGetValue((phase, difficulty), out PvfMeisterPhaseProfile value))
		{
			return value;
		}
		return phases[(phase, difficulty)] = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildMeister(content.GetMeister(), phase, difficulty, envelope);
	}
}
