namespace DNF115CN.Game.Protocol;

public sealed record ActivitySetting(int Id, string Mode, long? StartsAt, long? EndsAt, string? Title, bool Calendar, int Revision, long UpdatedAt);
