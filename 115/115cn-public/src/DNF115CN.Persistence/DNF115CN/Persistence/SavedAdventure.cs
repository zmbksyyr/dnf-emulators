namespace DNF115CN.Persistence;

public sealed record SavedAdventure(string RunId, long Revision, byte[] Payload, bool Closed);
