namespace DNF115CN.Persistence;

public sealed record RubyCurseAccountChange(string Period, long ExpectedRevision, byte[] Payload);
