namespace DNF115CN.Persistence;

public sealed record RosterBackgroundUnlock(RosterBackgroundRecord Background, long ExpiresAt, long Now);
