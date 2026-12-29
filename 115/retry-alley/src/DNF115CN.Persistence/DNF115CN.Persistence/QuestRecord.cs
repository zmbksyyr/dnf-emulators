namespace DNF115CN.Persistence;

public sealed record QuestRecord(ushort Id, uint Remaining, string? CycleKey = null);
