using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// Native ab2320/ab3810/ab2d40: exact custom-quest shape plus an enchanter admission ancestor.
public static class Cn110ExpertPractice
{
    public sealed record ExpertEnchant : PvfQuestObjectives.Objective;

    public static bool Matches(PvfContentRecord quest, IReadOnlyDictionary<ushort, PvfContentRecord> quests)
    {
        var sections = quest.Sections;
        if (!Integers(sections, "[job change quest]").SequenceEqual(new[] { 20 }) ||
            !IsString(sections, "[type]", "[custom quest]") ||
            !Integers(sections, "[sub type]").SequenceEqual(new[] { 1 }) ||
            !Integers(sections, "[int data]").SequenceEqual(new[] { 1, 0, 1 }) ||
            sections.TryGetProperty("[dungeon info]", out _)) return false;
        var pending = new Stack<int>(Integers(sections, "[pre required quest]"));
        var seen = new HashSet<ushort>();
        while (pending.TryPop(out int raw))
        {
            if (raw <= 0 || raw >= ushort.MaxValue || !seen.Add((ushort)raw) || !quests.TryGetValue((ushort)raw, out var parent)) continue;
            if (Cn110ExpertJobCatalog.QuestJob(parent.Sections) == 1) return true;
            foreach (int previous in Integers(parent.Sections, "[pre required quest]")) pending.Push(previous);
        }
        return false;
    }

    private static bool IsString(JsonElement sections, string key, string expected) =>
        sections.ValueKind == JsonValueKind.Object && sections.TryGetProperty(key, out var rows) &&
        rows.ValueKind == JsonValueKind.Array && rows.GetArrayLength() == 1 &&
        rows[0].ValueKind == JsonValueKind.Array && rows[0].GetArrayLength() == 1 &&
        rows[0][0].ValueKind == JsonValueKind.String && rows[0][0].GetString() == expected;

    private static int[] Integers(JsonElement sections, string key)
    {
        if (sections.ValueKind != JsonValueKind.Object || !sections.TryGetProperty(key, out var rows) || rows.ValueKind != JsonValueKind.Array) return [];
        var values = new List<int>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array) return [];
            foreach (var value in row.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int n)) return [];
                values.Add(n);
            }
        }
        return values.ToArray();
    }

    // Called only after a successful personal enchant draw, before the shared inventory transaction.
    public static DungeonQuestProgress[] Prepare(ICharacterProgressStore characters, CharacterRecord character, PvfQuestChain chain)
    {
        var active = characters.ActiveQuests(character.AccountId, character.Id);
        var completed = characters.CompletedQuests(character.AccountId, character.Id);
        return active.Where(q => q.Remaining != 0 && chain.Objective(q.Id) is ExpertEnchant &&
                chain.CanAccept(character, q.Id, completed, active))
            .Select(q => new DungeonQuestProgress(q.Id, q.Remaining, 0)).ToArray();
    }
}
