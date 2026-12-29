namespace DNF115CN.Persistence;

public sealed record SpecialDungeonCommitResult(bool Replayed, long Revision, byte[] Response);
