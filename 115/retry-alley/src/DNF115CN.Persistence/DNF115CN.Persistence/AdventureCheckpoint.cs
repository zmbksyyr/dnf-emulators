namespace DNF115CN.Persistence;

public sealed record AdventureCheckpoint(string RunId, long ExpectedRevision, byte[] Payload, bool Closed = false);
