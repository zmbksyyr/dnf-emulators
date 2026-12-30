using System.Text.Json.Serialization;

namespace DNF115CN.Persistence;

public sealed record GmSnapshot(CharacterRecord Character, GmStoredItem[] Items, uint[] Completed, QuestRecord[] Active, long[] Mail, int SpBonus, int CustomizationBonus, string Revision, [property: JsonIgnore] string Audit, GmProfile? Profile = null);

public sealed record GmProfile(long Natural, long Extra, int Honor, int Points, int Used, int Job,
    int ExpertLevel, long ExpertExperience, uint OathItem, uint OathChoice, bool ShopOpen);
