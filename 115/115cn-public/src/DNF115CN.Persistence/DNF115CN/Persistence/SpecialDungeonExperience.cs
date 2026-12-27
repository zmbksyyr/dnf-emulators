namespace DNF115CN.Persistence;

public sealed record SpecialDungeonExperience(long ExpectedExperience, byte ExpectedLevel, uint Amount, byte Level, long? ExpectedAccountExperience = null);
