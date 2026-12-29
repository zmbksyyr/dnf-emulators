namespace DNF115CN.Persistence;

/// <summary>Account/season/week counter for a PVF-derived source.</summary>
public sealed record SeasonWeekRecord(
    long AccountId,
    int Season,
    string Week,
    long SourceId,
    byte SourceType,
    bool ClientSource,
    long Count,
    long Experience,
    long BonusExperience);
