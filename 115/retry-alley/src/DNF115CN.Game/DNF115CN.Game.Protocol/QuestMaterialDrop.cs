namespace DNF115CN.Game.Protocol;

public sealed record QuestMaterialDrop(int Monster, int Dungeon, int Difficulty, uint Item, uint Count, int Chance, uint Limit);
