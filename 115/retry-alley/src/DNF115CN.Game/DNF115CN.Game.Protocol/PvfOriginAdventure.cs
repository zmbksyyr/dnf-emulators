using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfOriginAdventure(PvfGameContent content, PvfOriginCatalog rules, PvfAdventureEnvelope envelope)
{
	private readonly PvfAdventureBuilder builder = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>()));

	private readonly Dictionary<int, PvfLegacyRaidScene> scenes = new Dictionary<int, PvfLegacyRaidScene>();

	public PvfLegacyRaidScene Build(int greed)
	{
		lock (scenes)
		{
			PvfLegacyRaidScene result;
			if (!scenes.TryGetValue(greed, out PvfLegacyRaidScene value))
			{
				PvfLegacyRaidScene pvfLegacyRaidScene = (scenes[greed] = builder.BuildOrigin(rules, greed, envelope));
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
