using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Sirocco conquest counts (sirocochallenge.etc):
    //   daily entry 1, weekly entry 2 (an "entry" = starting a run at
    //   100000531; resuming a run already started today consumes nothing).
    //   Day key = China 06:00, week key = Thursday 06:00 (same helpers as
    //   DungeonCounts). The cleared-dungeon set of the current run is
    //   persisted here so a relog resumes the run instead of soft-locking
    //   the day (daily entry already consumed). Clearing 100000539 ends
    //   the run and empties the set.
    // Stored per character in StateJson:
    //   sirocochallenge_day / sirocochallenge_week (yyyyMMdd keys),
    //   sirocochallenge_daily / sirocochallenge_weekly,
    //   sirocochallenge_cleared (JSON array of dungeon ids).
    // NOT stored: the account-bound 3-character limit
    // ([account character limit] 3) — the store has no account-level
    // state; not enforced.

    public sealed record SiroccoChallengeState(int Daily, int Weekly, uint[] Cleared);

    private static uint[] ReadCleared(JsonObject root)
    {
        try
        {
            if (root["sirocochallenge_cleared"] is JsonArray arr)
                return arr.Select(n => n?.GetValue<uint>() ?? 0u).Where(v => v != 0).Distinct().ToArray();
        }
        catch { }
        return Array.Empty<uint>();
    }

    private static string NormalizeSiroccoChallengeState(string state, DateTimeOffset now, out SiroccoChallengeState counts)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        string day = DungeonCountsDay(now);
        string week = DungeonCountsWeek(now);
        string prevDay = root["sirocochallenge_day"]?.GetValue<string>();
        string prevWeek = root["sirocochallenge_week"]?.GetValue<string>();
        int daily = ReadCount(root, "sirocochallenge_daily");
        int weekly = ReadCount(root, "sirocochallenge_weekly");
        uint[] cleared = ReadCleared(root);
        bool changed = false;
        if (!string.Equals(prevDay, day, StringComparison.Ordinal))
        {
            daily = 0; cleared = Array.Empty<uint>(); changed = true;
        }
        if (!string.Equals(prevWeek, week, StringComparison.Ordinal))
        {
            weekly = 0; cleared = Array.Empty<uint>(); changed = true;
        }
        counts = new SiroccoChallengeState(daily, weekly, cleared);
        if (!changed) return state;
        root["sirocochallenge_day"] = day;
        root["sirocochallenge_week"] = week;
        root["sirocochallenge_daily"] = daily;
        root["sirocochallenge_weekly"] = weekly;
        root["sirocochallenge_cleared"] = new JsonArray(cleared.Select(c => (JsonNode)c).ToArray());
        return root.ToJsonString();
    }

    public static SiroccoChallengeState GetSiroccoChallengeState(CharRow row, DateTimeOffset now)
    {
        NormalizeSiroccoChallengeState(row.StateJson, now, out var counts);
        return counts;
    }

    // Start (or resume) a conquest run. Resume (cleared non-empty today)
    // consumes no entry. New run consumes daily+weekly entry; granted=false
    // means the daily/weekly entry for this period is already used up.
    // Returns the saved row, or null when the save lost the race.
    public CharRow TryStartSiroccoChallengeRun(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        string state = NormalizeSiroccoChallengeState(expected.StateJson, now, out var counts);
        if (counts.Cleared.Length > 0) { granted = true; return expected; }
        if (UnlimitedEntries) { granted = true; return expected; }
        if (counts.Daily >= SiroccoChallengeDungeons.DailyEntryCap
            || counts.Weekly >= SiroccoChallengeDungeons.WeeklyEntryCap) return expected;
        var root = JsonNode.Parse(state)!.AsObject();
        root["sirocochallenge_daily"] = counts.Daily + 1;
        root["sirocochallenge_weekly"] = counts.Weekly + 1;
        granted = true;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    // Record one conquest dungeon clear. Clearing 100000539 ends the run
    // (cleared set emptied). Returns the saved row, or null when the save
    // lost the optimistic-concurrency race.
    public CharRow RecordSiroccoChallengeClear(CharRow expected, uint dungeonId, DateTimeOffset now)
    {
        if (expected == null) return null;
        return CommitCharacterState(expected, PlanSiroccoChallengeClear(expected, dungeonId, now).StateJson);
    }

    private static CharRow PlanSiroccoChallengeClear(CharRow expected, uint dungeonId, DateTimeOffset now)
    {
        string state = NormalizeSiroccoChallengeState(expected.StateJson, now, out var counts);
        var root = JsonNode.Parse(state)!.AsObject();
        uint[] cleared;
        if (dungeonId == 100000539u) cleared = Array.Empty<uint>();
        else
        {
            var list = counts.Cleared.ToList();
            if (!list.Contains(dungeonId)) list.Add(dungeonId);
            cleared = list.ToArray();
        }
        root["sirocochallenge_cleared"] = new JsonArray(cleared.Select(c => (JsonNode)c).ToArray());
        return expected with { StateJson = root.ToJsonString() };
    }
}
