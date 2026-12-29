namespace DNF115CN.Game.Protocol;

public sealed record ActivityChange(int Id, string Action, int ExpectedRevision, long? StartsAt = null, long? EndsAt = null, string? Title = null, bool? Calendar = null);
