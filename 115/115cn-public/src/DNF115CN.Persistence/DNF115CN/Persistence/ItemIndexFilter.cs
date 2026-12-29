namespace DNF115CN.Persistence;

public sealed record ItemIndexFilter(string? Query, string? Kind, string? Type, int? Rarity, int MinLevel, int MaxLevel, int? SetIndex, string? Jobs = null, string? Job = null);
