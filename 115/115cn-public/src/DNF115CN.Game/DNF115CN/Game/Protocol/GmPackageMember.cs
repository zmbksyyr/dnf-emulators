namespace DNF115CN.Game.Protocol;

public sealed record GmPackageMember(uint Item, string Name, string Type, int Count, string? Reject);
