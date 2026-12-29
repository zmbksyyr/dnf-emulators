using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record GmItemPreview(uint Item, string Name, string Reference, string Kind, string Type, int? Rarity, string RarityName, int Level, string Jobs, int? StackLimit, bool ImportScript, string? Reject, IReadOnlyList<KeyValuePair<string, string>> Texts);
