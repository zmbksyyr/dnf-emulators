using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfAzureMainAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	private readonly Dictionary<int, QuestAdventureProfile> profiles = new Dictionary<int, QuestAdventureProfile>();

	public QuestAdventureProfile Build(int maze)
	{
		if (profiles.TryGetValue(maze, out QuestAdventureProfile value))
		{
			return value;
		}
		return profiles[maze] = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildAzureMain(content.GetAzureMain(), maze, envelope);
	}
}
