namespace DNF115CN.Game.Protocol;

public sealed record PvfCastleProfile(QuestAdventureProfile Profile, PvfCastleCatalog.Cell Start, PvfCastleCatalog.Cell Boss, uint[] ClearMonsters);
