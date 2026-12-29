namespace DNF115CN.Game.Protocol;

public sealed record GmBrowseRow(uint Id, string Name, string Reference, string Kind, string Type, int? Rarity, string RarityName, int Level, string Jobs, int? SetIndex, int? StackLimit, bool ImportScript, string? Reject, bool IsContainer = false, bool InPackage = false);
