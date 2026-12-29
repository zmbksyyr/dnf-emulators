namespace DNF115CN.Persistence;

public sealed record ActivityEventRecord(long Account, int Event, string Edition, string State, long Revision, long UpdatedAt);
