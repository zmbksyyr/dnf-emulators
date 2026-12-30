namespace DNF115CN.Persistence;

public sealed record SpecialDungeonQuestProgress(SpecialDungeonOwner Owner, DungeonQuestProgress Progress, string? HuntEvent = null, byte? ServerGroup = null);
