namespace DNF115CN.Persistence;

public sealed record ItemIndexRow(uint Id, string Kind, string Type, int? Rarity, int Level, int? Grade, string Name, string Reference, string Jobs, int? SetIndex, int? StackLimit, string? IconPath, int? IconIndex, bool ImportScript, bool IsContainer = false, bool InPackage = false);
