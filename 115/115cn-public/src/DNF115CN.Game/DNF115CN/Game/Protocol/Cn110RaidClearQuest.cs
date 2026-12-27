using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed record Cn110RaidClearQuest(int Raid, int Phase, uint Count, int Subtype = 0) : PvfQuestObjectives.Objective
{
    public const int NabelMinimumFame = 47684;

    public static Cn110RaidClearQuest? Read(PvfContentRecord record)
    {
        var expected = record.Id switch
        {
            22736 => ("contents/2024/asrahanraid_scenario/quest/guide/asrahanraid_guide.qst", 11, 3, 1, 0),
            22737 => ("contents/2024/asrahanraid_scenario/quest/guide/asrahanraid_reward.qst", 11, 3, 5, 0),
            22947 => ("contents/2025/artificialgodraid/quest/guide/artificialgodraid_guide.qst", 12, 2, 1, 3),
            22948 => ("contents/2025/artificialgodraid/quest/guide/artificialgodraid_reward.qst", 12, 2, 5, 6),
            _ => default
        };
        var (path, raid, phase, count, subtype) = expected;
        if (path == null || !record.Path.Replace('\\', '/').Equals(path, StringComparison.OrdinalIgnoreCase))
            return null;
        var s = record.Sections;
        if (raid == 12 && !Numbers(s, "[fame value]", NabelMinimumFame)) return null;
        if (Row(s, "[type]") is not [var type] || type.ValueKind != JsonValueKind.String ||
            type.GetString() != "[raid phase clear]" || !Numbers(s, "[sub type]", subtype) ||
            !Numbers(s, "[int data]", 0, raid, count, phase) ||
            (s.TryGetProperty("[check count]", out _) ? !Numbers(s, "[check count]", count) : count != 1))
            return null;
        // Both Nabel quests encode 2 here, while every Nabel mode has one combat
        // phase. Their localized conditions refer to the final clear of that phase.
        int clearPhase = raid == 12 ? 1 : phase;
        return new(raid, clearPhase, checked((uint)count), subtype);
    }

    private static JsonElement[] Row(JsonElement sections, string key)
    {
        if (sections.ValueKind != JsonValueKind.Object || !sections.TryGetProperty(key, out var rows) ||
            rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 || rows[0].ValueKind != JsonValueKind.Array) return [];
        return rows[0].EnumerateArray().ToArray();
    }

    private static bool Numbers(JsonElement sections, string key, params int[] expected)
    {
        var row = Row(sections, key);
        return row.Length == expected.Length && row.Select((v, i) =>
            v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n == expected[i]).All(m => m);
    }

    public static SpecialDungeonQuestProgress[] Progress(SpecialDungeonOwner owner, int raid, int phase,
        string difficulty, IEnumerable<QuestRecord> active, Func<ushort, PvfQuestObjectives.Objective?> objective)
    {
        if (raid is not (11 or 12)) return [];
        var plan = new List<SpecialDungeonQuestProgress>();
        foreach (var q in active)
        {
            if (q.Remaining != 0 && objective(q.Id) is Cn110RaidClearQuest rule &&
                rule.Raid == raid && rule.Phase == phase && q.Remaining <= rule.Count &&
                rule.AllowsDifficulty(difficulty))
                plan.Add(new(owner, new DungeonQuestProgress(q.Id, q.Remaining, q.Remaining - 1)));
        }
        return plan.ToArray();
    }

    private bool AllowsDifficulty(string mode) => (Raid, Subtype) switch
    {
        (11, 0) or (12, 6) => mode is "normal" or "hard",
        (12, 3) => mode is "normal" or "hard" or "single" or "match",
        _ => false
    };
}

// One delivery cursor per Mist run/connection. Storage was committed before these notifications.
public sealed class Cn110MistResultDelivery
{
    private bool inventorySent;
    private bool progressSent;
    public async Task<bool> PublishAsync(Func<bool> stillSelected, Func<Task> inventory,
        Func<Task>? progress, Action<IOException> failed)
    {
        if (!stillSelected()) return false;
        try
        {
            if (!inventorySent)
            {
                await inventory();
                inventorySent = true;
                if (!stillSelected()) return false;
            }
            if (!stillSelected()) return false;
            if (!progressSent && progress != null)
            {
                await progress();
                progressSent = true;
                if (!stillSelected()) return false;
            }
            return true;
        }
        catch (IOException error)
        {
            failed(error);
            return false;
        }
    }
}
