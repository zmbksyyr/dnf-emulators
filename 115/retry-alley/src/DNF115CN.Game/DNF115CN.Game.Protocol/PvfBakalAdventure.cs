using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBakalAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	private readonly Dictionary<(int Dungeon, int Maze, int X, int Y), QuestAdventureProfile> profiles = new Dictionary<(int, int, int, int), QuestAdventureProfile>();

	public QuestAdventureProfile Build(PvfBakalNavigation.Destination destination)
	{
		(int, int, int, int) key = (destination.Dungeon, destination.Maze, destination.X, destination.Y);
		if (!profiles.TryGetValue(key, out QuestAdventureProfile value))
		{
			profiles.Add(key, value = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildBakal(destination, envelope));
		}
		return value;
	}
}
