using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public sealed partial class CharStore
{
    // Start with free job grants independently of learned town skills.
    public static Dictionary<int, (int Level, int Slot)> GetDuelSkills(CharRow row)
    {
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty("duel_skills", out var value) && value.ValueKind == JsonValueKind.Array)
            {
                var result = new Dictionary<int, (int Level, int Slot)>();
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Array) continue;
                    var fields = item.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out _)).Select(v => v.GetInt32()).ToArray();
                    if (fields.Length == 3 && fields[0] > 0 && fields[1] >= 0 && fields[2] >= 0) result[fields[0]] = (fields[1], fields[2]);
                }
                return result;
            }
        }
        catch { }
        return InitialDuelSkills(row);
    }

    private static Dictionary<int, (int Level, int Slot)> InitialDuelSkills(CharRow row) =>
        SkillBranches.Initial(GetGrowType(row), row.Level, row.Job, duel: true)
            .ToDictionary(skill => skill[0], skill => (Level: skill[1], Slot: skill[2]));

    internal static Dictionary<int, (int Level, int Slot)> GetDuelSkillsForClient(CharRow row)
    {
        var skills = GetDuelSkills(row);
        byte grow = GetGrowType(row);
        int formOverride = DuelSkillRules.FormOverrideSkill(row.Job, grow);

        // Explicit zeroes clear ranks from the town skill tree in both client snapshots.
        // An existing rank can be a legitimate purchase, so only suppress a saved
        // rank when its PvE action override has been verified separately.
        foreach (var grant in DuelSkillRules.OmittedAwakeningGrants(row.Job, grow))
        {
            int skillId = grant[0];
            if (row.Level >= grant[2]) skills.TryAdd(skillId, (0, 255));
        }
        if (formOverride != 0 && skills.TryGetValue(formOverride, out var saved))
            skills[formOverride] = (0, saved.Slot);
        return skills;
    }

    public static long GetDuelSpSpent(CharRow row)
    {
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (doc.RootElement.TryGetProperty("duel_sp_spent", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var spent)) return Math.Max(0L, spent);
        }
        catch { }
        return 0;
    }

    public static long AvailableDuelSp(CharRow row) => Math.Max(0L, DuelSkillRules.SpBudget - GetDuelSpSpent(row));

    public static int AvailableDuelTp(CharRow row)
    {
        if (row == null) return 0;
        int spent = 0;
        foreach (var pair in GetDuelSkills(row))
        {
            var def = SkillBranches.Get(row.Job, pair.Key, GetGrowType(row));
            if (def?.UsesTp == true) for (int rank = 1; rank <= pair.Value.Level; rank++) spent += SkillCatalog.Cost(def, rank);
        }
        return Math.Max(0, Math.Clamp(row.Level - 49, 0, 51) - spent);
    }

    internal static HashSet<int> DuelLegacyFreeRanks(CharRow row, IReadOnlyDictionary<int, (int Level, int Slot)> skills)
    {
        using var doc = JsonDocument.Parse(row.StateJson);
        var root = doc.RootElement;
        if (root.TryGetProperty("duel_legacy_free_ranks", out var saved) && saved.ValueKind == JsonValueKind.Array)
            return saved.EnumerateArray()
                .Where(id => id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out _))
                .Select(id => id.GetInt32()).ToHashSet();

        // Older profiles granted rank one at awakening. Record the existing ranks
        // before the next edit so later purchases on the same profile are charged normally.
        if (!root.TryGetProperty("duel_skills", out var profile) || profile.ValueKind != JsonValueKind.Array)
            return new();
        return DuelSkillRules.OmittedAwakeningGrants(row.Job, GetGrowType(row))
            .Where(grant => row.Level >= grant[2] && skills.GetValueOrDefault(grant[0]).Level > 0)
            .Select(grant => grant[0]).ToHashSet();
    }

    private static string WithDuelSkillsAndSpSpent(string stateJson, IReadOnlyDictionary<int, (int Level, int Slot)> skills, long spSpent, IEnumerable<int> legacyFreeRanks)
    {
        try
        {
            var root = JsonNode.Parse(stateJson)?.AsObject() ?? new JsonObject();
            var rows = new JsonArray();
            foreach (var item in skills.OrderBy(k => k.Key))
                rows.Add(new JsonArray(JsonValue.Create(item.Key), JsonValue.Create(item.Value.Level), JsonValue.Create(item.Value.Slot)));
            root["duel_skills"] = rows;
            root["duel_sp_spent"] = Math.Max(0L, spSpent);
            var freeRanks = new JsonArray();
            foreach (int id in legacyFreeRanks.OrderBy(id => id))
                if (skills.GetValueOrDefault(id).Level > 0) freeRanks.Add(id);
            root["duel_legacy_free_ranks"] = freeRanks;
            return root.ToJsonString();
        }
        catch { return stateJson; }
    }

    public CharRow EnsureDuelSkillProfile(string accountId, CharRow expected)
    {
        try
        {
            using var doc = JsonDocument.Parse(expected.StateJson);
            if (doc.RootElement.TryGetProperty("duel_skills", out var profile) && profile.ValueKind == JsonValueKind.Array) return NormalizeDuelSkillQuestDiscount(expected) ?? expected;
        }
        catch { }
        var created = SetDuelSkillsAndSpSpent(accountId, expected, InitialDuelSkills(expected), 0, clearLegacyGrants: true) ?? expected;
        return NormalizeDuelSkillQuestDiscount(created) ?? created;
    }

    internal CharRow? SetDuelSkillsAndSpSpent(string accountId, CharRow expected, IReadOnlyDictionary<int, (int Level, int Slot)> skills, long spSpent, bool clearLegacyGrants = false, IEnumerable<int>? removeLegacyFreeRanks = null)
    {
        if (accountId != expected.AccountId) return null;
        var legacyFreeRanks = clearLegacyGrants ? new HashSet<int>() : DuelLegacyFreeRanks(expected, GetDuelSkills(expected));
        if (removeLegacyFreeRanks != null) legacyFreeRanks.ExceptWith(removeLegacyFreeRanks);
        string state = WithDuelSkillsAndSpSpent(expected.StateJson, skills, spSpent, legacyFreeRanks);
        return CommitCharacterState(expected, state);
    }

    public CharRow? ResetDuelLearnedSkills(string accountId, CharRow expected)
    {
        var skills = GetDuelSkills(expected);
        var planned = new Dictionary<int, (int Level, int Slot)>(skills);
        byte grow = GetGrowType(expected);
        var floors = SkillBranches.Initial(grow, expected.Level, expected.Job, duel: true).ToDictionary(x => x[0], x => x[1]);
        var legacyFreeRanks = DuelLegacyFreeRanks(expected, skills);
        int formOverride = DuelSkillRules.FormOverrideSkill(expected.Job, grow);
        bool questDiscount = GetCompletedQuests(expected).Contains(SkillQuestDiscounts.QuestId);
        long refund = 0;
        foreach (var pair in skills)
        {
            var def = SkillBranches.Get(expected.Job, pair.Key, grow);
            if (def == null) continue;
            bool legacyFree = legacyFreeRanks.Contains(pair.Key);
            bool suppressForm = pair.Key == formOverride;
            int floor = suppressForm ? 0 : Math.Max(floors.GetValueOrDefault(pair.Key), legacyFree ? 1 : 0);
            if (pair.Value.Level <= floor) continue;
            int paidRankStart = Math.Max(floor + 1, legacyFree ? 2 : 1);
            if (!def.UsesTp) for (int rank = paidRankStart; rank <= pair.Value.Level; rank++) refund += SkillQuestDiscounts.Cost(expected.Job, pair.Key, def, rank, questDiscount);

            // Retain the dormant passive's slot for the level-zero client entry.
            if (floor == 0 && !suppressForm) planned.Remove(pair.Key);
            else planned[pair.Key] = (floor, pair.Value.Slot);
        }
        SkillBranches.Grant(planned, grow, expected.Level, expected.Job, duel: true);
        if (formOverride != 0 && planned.TryGetValue(formOverride, out var suppressed))
            planned[formOverride] = (0, suppressed.Slot);
        bool unknown = planned.Keys.Any(id => SkillBranches.Get(expected.Job, id, grow) == null);
        long remaining = unknown ? Math.Max(0, GetDuelSpSpent(expected) - refund) : 0;
        return SetDuelSkillsAndSpSpent(accountId, expected, planned, remaining);
    }
}
