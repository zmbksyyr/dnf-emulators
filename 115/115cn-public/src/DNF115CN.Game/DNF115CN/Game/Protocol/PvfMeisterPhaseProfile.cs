namespace DNF115CN.Game.Protocol;

public sealed record PvfMeisterPhaseProfile(int Phase, QuestAdventureProfile Profile, PvfMeisterCatalog.Cell Start, PvfMeisterCatalog.Cell Boss, uint[] ClearMonsters);
