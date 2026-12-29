namespace DNF115CN.Game.Protocol;

public sealed record DungeonDropOverride(int DungeonId, int? Difficulty, DropPercentages Rates);
