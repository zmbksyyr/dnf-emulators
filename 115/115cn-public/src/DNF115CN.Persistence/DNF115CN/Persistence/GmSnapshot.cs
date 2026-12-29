using System.Text.Json.Serialization;

namespace DNF115CN.Persistence;

public sealed record GmSnapshot(CharacterRecord Character, GmStoredItem[] Items, uint[] Completed, QuestRecord[] Active, long[] Mail, int SpBonus, int CustomizationBonus, string Revision, [property: JsonIgnore] string Audit);
