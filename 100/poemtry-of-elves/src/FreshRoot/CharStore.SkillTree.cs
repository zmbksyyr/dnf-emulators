using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed record SkillTreeSnapshot(int Index, int Sp, int Tp, IReadOnlyList<(int Slot, int Skill, int Level)> Skills)
{
    internal IReadOnlyDictionary<int,int[]>? Commands {get;init;}
}

public sealed partial class CharStore
{
    private const string SkillTreeExpandedKey = "skill_tree_expanded";
    private const string SkillTreeActiveKey = "skill_tree_active";
    private const string SkillTreeInactiveKey = "skill_tree_inactive";
    private const string SkillTreeInactiveSpKey = "skill_tree_inactive_sp_spent";

    public static bool IsSkillTreeExpanded(CharRow row)
    {
        if (row == null) return false;
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            return doc.RootElement.TryGetProperty(SkillTreeExpandedKey, out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch { return false; }
    }

    public static int GetActiveSkillTree(CharRow row)
    {
        if (row == null || !IsSkillTreeExpanded(row)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty(SkillTreeActiveKey, out var value) && value.ValueKind == JsonValueKind.Number)
                return Math.Clamp(value.GetInt32(), 0, 1);
        }
        catch { }
        return 0;
    }

    public static int SkillTreeWireIndex(CharRow? row) =>
        row != null && IsSkillTreeExpanded(row) ? GetActiveSkillTree(row) : 255;

    public static long GetInactiveSpSpent(CharRow row)
    {
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty(SkillTreeInactiveSpKey, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long spent))
                return Math.Max(0, spent);
        }
        catch { }
        return 0;
    }

    public static Dictionary<int, (int Level, int Slot)> GetInactiveSkillTree(CharRow row)
    {
        var result = new Dictionary<int, (int Level, int Slot)>();
        if (row == null) return result;
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty(SkillTreeInactiveKey, out var arr) || arr.ValueKind != JsonValueKind.Array) return result;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() < 3) continue;
                int skill = item[0].GetInt32();
                int level = item[1].GetInt32();
                int slot = item[2].GetInt32();
                if (skill > 0 && level >= 0 && slot >= 0) result[skill] = (level, slot);
            }
        }
        catch { }
        return result;
    }

    internal static Dictionary<int, (int Level, int Slot)> SkillsForDisplay(CharRow row, bool skillMaster, bool inactive = false)
    {
        int learningLevel = row.Level + (skillMaster ? 5 : 0);
        if (!inactive) return AwakeningFreeSkills.Apply(row, GetStoredSkills(row), learningLevel);
        var skills = GetInactiveSkillTree(row);
        return skillMaster ? AwakeningFreeSkills.Apply(row, skills, learningLevel) : skills;
    }

    public static List<(int Skill, int Level)>? GetInactiveSkillTreeClient(CharRow? row, bool skillMaster = false)
    {
        if (row == null || !IsSkillTreeExpanded(row)) return null;
        return SkillsForDisplay(row, skillMaster, inactive: true).OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value.Level)).ToList();
    }

    private static int TpForSkills(CharRow row, IReadOnlyDictionary<int, (int Level, int Slot)> skills)
    {
        int spent = 0;
        foreach (var pair in skills)
        {
            var def = SkillBranches.Get(row.Job, pair.Key, GetGrowType(row));
            if (def?.UsesTp != true) continue;
            for (int rank = 1; rank <= pair.Value.Level; rank++) spent += SkillCatalog.Cost(def, rank);
        }
        return Math.Max(0, Math.Clamp(row.Level - 49, 0, 51) - spent);
    }

    private static List<(int Slot, int Skill, int Level)> SkillRows(IReadOnlyDictionary<int, (int Level, int Slot)> skills) =>
        skills.Select(kv => (kv.Value.Slot, kv.Key, kv.Value.Level))
            .OrderBy(v => v.Item1).ThenBy(v => v.Item2).ToList();

    public static IReadOnlyList<SkillTreeSnapshot> GetSkillTreeSnapshots(CharRow row, bool skillMaster = false)
    {
        if (row == null) return Array.Empty<SkillTreeSnapshot>();
        var activeSkills = SkillsForDisplay(row, skillMaster);
        int activeSp = (int)Math.Max(0, AvailableSp(row));
        int activeTp = AvailableTp(row);
        int activeIndex = GetActiveSkillTree(row);
        var commands=SkillCommands(row);
        var active = new SkillTreeSnapshot(activeIndex, activeSp, activeTp, SkillRows(activeSkills)){Commands=commands};
        if (!IsSkillTreeExpanded(row)) return new[] { active };
        var inactiveSkills = SkillsForDisplay(row, skillMaster, inactive: true);
        int inactiveSp = (int)Math.Max(0, TotalSpForLevel(row.Level) - GetInactiveSpSpent(row));
        int inactiveTp = TpForSkills(row, inactiveSkills);
        var inactive = new SkillTreeSnapshot(activeIndex ^ 1, inactiveSp, inactiveTp, SkillRows(inactiveSkills)){Commands=commands};
        return activeIndex == 0 ? new[] { active, inactive } : new[] { inactive, active };
    }

    private static JsonArray ToSkillArray(IEnumerable<KeyValuePair<int, (int Level, int Slot)>> skills)
    {
        var arr = new JsonArray();
        foreach (var kv in skills.OrderBy(x => x.Key))
            arr.Add(new JsonArray(JsonValue.Create(kv.Key), JsonValue.Create(kv.Value.Level), JsonValue.Create(kv.Value.Slot)));
        return arr;
    }

    private static JsonArray InitialSkillArray(CharRow row)
    {
        var arr = new JsonArray();
        foreach (var s in SkillBranches.Initial(GetGrowType(row), row.Level, row.Job))
            if (s.Length >= 3) arr.Add(new JsonArray(JsonValue.Create(s[0]), JsonValue.Create(s[1]), JsonValue.Create(s[2])));
        return arr;
    }

    private static string WithSkillTreeUnlockedState(string state, CharRow row)
    {
        try
        {
            var root = JsonNode.Parse(state)?.AsObject() ?? new JsonObject();
            root[SkillTreeExpandedKey] = true;
            root[SkillTreeActiveKey] = 0;
            root[SkillTreeInactiveKey] = InitialSkillArray(row);
            root[SkillTreeInactiveSpKey] = 0L;
            return root.ToJsonString();
        }
        catch { return state; }
    }

    public CharRow? UnlockSkillTree(string accountId, int charId)
    {
        var row = FindCharacter(charId);
        if (row == null || row.AccountId != accountId || IsSkillTreeExpanded(row)) return null;
        return CommitCharacterState(row, WithSkillTreeUnlockedState(row.StateJson, row));
    }

    internal static string WithSkillTreeUnlocked(string state, CharRow row) => WithSkillTreeUnlockedState(state, row);

    public CharRow? SwitchSkillTree(CharRow expected, int reportedCurrent, out string error)
    {
        error = "";
        if (expected == null || !IsSkillTreeExpanded(expected)) { error = "not-expanded"; return null; }
        int active = GetActiveSkillTree(expected);
        if (reportedCurrent < 0 || reportedCurrent > 1 || reportedCurrent != active) { error = "stale"; return null; }
        try
        {
            var activeSkills = GetSkills(expected);
            long activeSp = GetSpSpent(expected);
            var inactiveSkills = GetInactiveSkillTree(expected);
            long inactiveSp = GetInactiveSpSpent(expected);
            int target = active ^ 1;
            var root = JsonNode.Parse(expected.StateJson)?.AsObject() ?? new JsonObject();
            root[SkillTreeExpandedKey] = true;
            root[SkillTreeActiveKey] = target;
            // SkillBranches.Initial may contain zero-level sentinel rows; only keep real learned/sentinel rows.
            root["skills"] = ToSkillArray(inactiveSkills.Where(kv => kv.Value.Level > 0 || kv.Value.Slot == 255).Select(kv => new KeyValuePair<int, (int Level, int Slot)>(kv.Key, (kv.Value.Level, kv.Value.Slot))));
            root["sp_spent"] = inactiveSp;
            root[SkillTreeInactiveKey] = ToSkillArray(activeSkills);
            root[SkillTreeInactiveSpKey] = activeSp;
            return CommitCharacterState(expected, root.ToJsonString());
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }
}
