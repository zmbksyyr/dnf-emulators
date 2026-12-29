using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfGraveAdventure(PvfGameContent content, PvfGraveCatalog rules, PvfAdventureEnvelope envelope)
{
	private readonly PvfAdventureBuilder builder = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));

	private readonly Dictionary<(int Stage, bool Bonus), PvfLegacyRaidScene> scenes = new Dictionary<(int, bool), PvfLegacyRaidScene>();

	public PvfLegacyRaidScene Build(int stage, bool bonus = false)
	{
		lock (scenes)
		{
			PvfLegacyRaidScene result;
			if (!scenes.TryGetValue((stage, bonus), out PvfLegacyRaidScene value))
			{
				PvfLegacyRaidScene pvfLegacyRaidScene = (scenes[(stage, bonus)] = builder.BuildGrave(rules, stage, bonus, envelope));
				result = pvfLegacyRaidScene;
			}
			else
			{
				result = value;
			}
			return result;
		}
	}
}
