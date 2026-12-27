using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed class PvfNabelAdventure(PvfGameContent content, PvfAdventureEnvelope envelope)
{
	private readonly Dictionary<(int Dungeon, byte Difficulty), QuestAdventureProfile> profiles = new Dictionary<(int, byte), QuestAdventureProfile>();

	public QuestAdventureProfile Build(int dungeon, byte difficulty)
	{
		if (!profiles.TryGetValue((dungeon, difficulty), out QuestAdventureProfile value))
		{
			profiles.Add((dungeon, difficulty), value = new PvfAdventureBuilder(content, new PvfAdventureTemplates(envelope, envelope, new Dictionary<string, int[]>())).BuildObjectRaid(dungeon, envelope).SelectDifficulty(difficulty));
		}
		return value;
	}
}
