namespace DNF115CN.Persistence;

public sealed record SavedSpecialDungeon(string RunId, string Content, string RulesHash, long Revision, byte[] Payload, bool Closed, SpecialDungeonOwner[] Owners);
