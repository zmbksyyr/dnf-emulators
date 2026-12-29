namespace DNF115CN.Persistence;

public sealed record DungeonUsageSnapshot(string Scope, uint Dungeon, DungeonUsagePolicy Policy, int Revives, int Potions);
