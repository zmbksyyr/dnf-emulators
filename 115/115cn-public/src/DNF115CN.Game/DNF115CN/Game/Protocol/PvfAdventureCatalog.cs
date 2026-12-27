namespace DNF115CN.Game.Protocol;

public sealed record PvfAdventureCatalog(QuestAdventureProfile[] Ordinary, QuestAdventureProfile[] Quests, PvfAdventureExclusion[] Excluded);
