using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Dungeon entry/reward counters: Eye of Insight (Oculus) + Fiend War (Evildom War).
    // Limits from the client Script.pvf (etc/semiraid/theoculus/theoculus.etc and
    // etc/semiraid/evildomwar/evildomwar.etc):
    //   Eye of Insight mode 2 (single): daily entry 1, weekly entry 2, weekly boss reward 1.
    //   Fiend War: daily entry 1, weekly entry 1; no separate reward limit
    //     (the entry limit IS the reward limit).
    // Oculus mode rules live in CharStore.SpecialEntry.cs (PlanSpecialRun, per mode):
    //   mode 0: daily 1 / weekly 3 / weekly flip reward 2; mode 3: 8 fatigue, no entry
    //   limit, daily special reward 1 (oculus_abyss_reward_daily, reset daily 06:00).
    // Day key = China 06:00 (same as FatigueDay). Week key = Thursday 06:00 China time
    // (S100 weekly reset day 4 = Thursday).
    // Stored per character in StateJson:
    //   dungeon_counts_day / dungeon_counts_week (yyyyMMdd keys),
    //   oculus_daily / oculus_weekly / oculus_reward_weekly / oculus_abyss_reward_daily,
    //   fiend_daily / fiend_weekly.
    // Ozma (kind 8): ozma_daily (daily entry 1, wiki) / ozma_weekly (weekly
    // clear 2, ozma.etc WEEKLY CLEAR COUNT). Entry cost is an item
    // (490021188 x1), not fatigue, so Ozma does not use PlanSpecialRun.
    // Prey (kind 9): prey_daily (daily entry 1) / prey_weekly (weekly
    // entry 2, 17173). Entry cost is an item (10308560 x1), not fatigue.
    // Prey week key is Saturday 06:00 (prey_week), NOT the shared Thursday
    // week key — see CharStore.PreyEntry.cs.
    // Exile (kind 7): exile_daily (daily entry 1) / exile_weekly (weekly
    // entry 3) / exile_boss_reward_weekly (weekly boss reward 2). Entry is
    // 30 fatigue, deducted once at op1816 Start (PlanExileRun); the boss
    // quota is consumed at final-map settlement (GrantExileLootAsync).
    // Black Crow (kind 11): blackcrow_weekly (weekly entry 3, only the
    // weekly 521 + solo 663 charge 30 fatigue at op16 entry) /
    // blackcrow_reward_weekly (weekly reward 2) / blackcrow_final_daily
    // (final reward 1/day) / blackcrow_daily_522..525 (one special flip
    // per daily dungeon per day, 06:00 reset). Dailies pay only the generic
    // 1 fatigue at op16, no weekly count.

    public sealed record DungeonCounts(int OculusDaily, int OculusWeekly, int OculusRewardWeekly, int FiendDaily, int FiendWeekly, int OculusAbyssRewardDaily, int OzmaDaily, int OzmaWeekly, int PreyDaily, int PreyWeekly, int ExileDaily, int ExileWeekly, int ExileBossRewardWeekly, int BlackCrowWeekly, int BlackCrowRewardWeekly, int BlackCrowFinalDaily, int BlackCrowDaily522, int BlackCrowDaily523, int BlackCrowDaily524, int BlackCrowDaily525, int BlackCrowDaily = 0, int SiroccoRaidDaily = 0, int SiroccoRaidWeekly = 0, int CosmoFiendDaily = 0, int CosmoFiendWeekly = 0);

    public static string DungeonCountsDay(DateTimeOffset now) => FatigueDay(now);

    public static string DungeonCountsWeek(DateTimeOffset now)
    {
        var china = now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        int daysSinceThursday = ((int)china.DayOfWeek - 4 + 7) % 7;
        return china.Date.AddDays(-daysSinceThursday).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    }

    // Entry dungeon IDs (SpecialDungeons.Entry), NOT room IDs: the old
    // 100000163/164/165 were rooms of 100000007 and never matched a clear.
    public static bool IsOculusDungeon(uint dungeonId)
        => dungeonId is 100000007u or 400000389u or 100000213u or 100002669u;

    // Only the four real Fiend War entry modes (normal/hard/guide/1p); scenario maps 5430-5435
    // and challenge maps 100000225-230 are story/separate content and must not consume weekly entry counts.
    public static bool IsFiendWarDungeon(uint dungeonId)
        => dungeonId is >= 5416u and <= 5427u
            or >= 5436u and <= 5441u
            or >= 100002670u and <= 100002675u;

    public static bool IsPreyDungeon(uint dungeonId) => PreyRun.IsPreyDungeon(dungeonId);

    public static bool IsExileDungeon(uint dungeonId) => ExileRun.IsExileDungeon(dungeonId);

    public static bool IsBlackCrowDungeon(uint dungeonId) => BlackCrowRun.IsBlackCrowDungeon(dungeonId);

    private static int ReadCount(JsonObject root, string key)
    {
        try
        {
            if (root[key] is JsonValue v && v.GetValueKind() == JsonValueKind.Number)
                return Math.Max(0, v.GetValue<int>());
        }
        catch { }
        return 0;
    }

    private static string NormalizeDungeonCountsState(string state, DateTimeOffset now, out DungeonCounts counts)
    {
        var root = JsonNode.Parse(state)!.AsObject();
        string day = DungeonCountsDay(now);
        string week = DungeonCountsWeek(now);
        string preyWeek = PreyWeek(now);
        string prevDay = root["dungeon_counts_day"]?.GetValue<string>();
        string prevWeek = root["dungeon_counts_week"]?.GetValue<string>();
        string prevPreyWeek = root["prey_week"]?.GetValue<string>();
        int oculusDaily = ReadCount(root, "oculus_daily");
        int oculusWeekly = ReadCount(root, "oculus_weekly");
        int oculusReward = ReadCount(root, "oculus_reward_weekly");
        int oculusAbyssReward = ReadCount(root, "oculus_abyss_reward_daily");
        int fiendDaily = ReadCount(root, "fiend_daily");
        int fiendWeekly = ReadCount(root, "fiend_weekly");
        int ozmaDaily = ReadCount(root, "ozma_daily");
        int ozmaWeekly = ReadCount(root, "ozma_weekly");
        int preyDaily = ReadCount(root, "prey_daily");
        int preyWeekly = ReadCount(root, "prey_weekly");
        int exileDaily = ReadCount(root, "exile_daily");
        int exileWeekly = ReadCount(root, "exile_weekly");
        int exileBossReward = ReadCount(root, "exile_boss_reward_weekly");
        int blackCrowDaily = ReadCount(root, "blackcrow_daily");
        int blackCrowWeekly = ReadCount(root, "blackcrow_weekly");
        int blackCrowReward = ReadCount(root, "blackcrow_reward_weekly");
        int blackCrowFinal = ReadCount(root, "blackcrow_final_daily");
        int blackCrowDaily522 = ReadCount(root, "blackcrow_daily_522");
        int blackCrowDaily523 = ReadCount(root, "blackcrow_daily_523");
        int blackCrowDaily524 = ReadCount(root, "blackcrow_daily_524");
        int blackCrowDaily525 = ReadCount(root, "blackcrow_daily_525");
        int siroccoRaidDaily = ReadCount(root, "sirocco_raid_daily");
        int siroccoRaidWeekly = ReadCount(root, "sirocco_raid_weekly");
        int cosmoFiendDaily = ReadCount(root, "cosmofiend_daily");
        int cosmoFiendWeekly = ReadCount(root, "cosmofiend_weekly");
        bool changed = false;
        if (!string.Equals(prevDay, day, StringComparison.Ordinal))
        {
            oculusDaily = 0; oculusAbyssReward = 0; fiendDaily = 0; ozmaDaily = 0; preyDaily = 0; exileDaily = 0; blackCrowDaily = 0; blackCrowFinal = 0; blackCrowDaily522 = 0; blackCrowDaily523 = 0; blackCrowDaily524 = 0; blackCrowDaily525 = 0; siroccoRaidDaily = 0; cosmoFiendDaily = 0; changed = true;
        }
        if (!string.Equals(prevWeek, week, StringComparison.Ordinal))
        {
            oculusWeekly = 0; oculusReward = 0; fiendWeekly = 0; ozmaWeekly = 0; exileWeekly = 0; exileBossReward = 0; blackCrowWeekly = 0; blackCrowReward = 0; siroccoRaidWeekly = 0; cosmoFiendWeekly = 0; changed = true;
        }
        if (!string.Equals(prevPreyWeek, preyWeek, StringComparison.Ordinal))
        {
            preyWeekly = 0; changed = true;
        }
        counts = new DungeonCounts(oculusDaily, oculusWeekly, oculusReward, fiendDaily, fiendWeekly, oculusAbyssReward, ozmaDaily, ozmaWeekly, preyDaily, preyWeekly, exileDaily, exileWeekly, exileBossReward, blackCrowWeekly, blackCrowReward, blackCrowFinal, blackCrowDaily522, blackCrowDaily523, blackCrowDaily524, blackCrowDaily525, blackCrowDaily, siroccoRaidDaily, siroccoRaidWeekly, cosmoFiendDaily, cosmoFiendWeekly);
        if (!changed) return state;
        root["dungeon_counts_day"] = day;
        root["dungeon_counts_week"] = week;
        root["prey_week"] = preyWeek;
        root["oculus_daily"] = oculusDaily;
        root["oculus_weekly"] = oculusWeekly;
        root["oculus_reward_weekly"] = oculusReward;
        root["oculus_abyss_reward_daily"] = oculusAbyssReward;
        root["fiend_daily"] = fiendDaily;
        root["fiend_weekly"] = fiendWeekly;
        root["ozma_daily"] = ozmaDaily;
        root["ozma_weekly"] = ozmaWeekly;
        root["prey_daily"] = preyDaily;
        root["prey_weekly"] = preyWeekly;
        root["exile_daily"] = exileDaily;
        root["exile_weekly"] = exileWeekly;
        root["exile_boss_reward_weekly"] = exileBossReward;
        root["blackcrow_daily"] = blackCrowDaily;
        root["blackcrow_weekly"] = blackCrowWeekly;
        root["blackcrow_reward_weekly"] = blackCrowReward;
        root["blackcrow_final_daily"] = blackCrowFinal;
        root["blackcrow_daily_522"] = blackCrowDaily522;
        root["blackcrow_daily_523"] = blackCrowDaily523;
        root["blackcrow_daily_524"] = blackCrowDaily524;
        root["blackcrow_daily_525"] = blackCrowDaily525;
        root["sirocco_raid_daily"] = siroccoRaidDaily;
        root["sirocco_raid_weekly"] = siroccoRaidWeekly;
        root["cosmofiend_daily"] = cosmoFiendDaily;
        root["cosmofiend_weekly"] = cosmoFiendWeekly;
        return root.ToJsonString();
    }

    // Effective counts for display (day/week reset applied in memory; not committed).
    public static DungeonCounts GetDungeonCounts(CharRow row, DateTimeOffset now)
    {
        NormalizeDungeonCountsState(row.StateJson, now, out var counts);
        return counts;
    }

    // 界面/组队展示用：无限入场次数开启时按“未使用”返回，避免开启前已消耗次数导致显示为 0 次。
    public DungeonCounts DisplayDungeonCounts(CharRow row, DateTimeOffset now) =>
        UnlimitedEntries ? new DungeonCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0) : GetDungeonCounts(row, now);


    // Record one clear of a counted dungeon. Returns the saved row when a counter
    // moved, the input row unchanged when the dungeon is not counted, null when
    // the save lost the optimistic-concurrency race.
    public CharRow RecordDungeonClear(CharRow expected, uint dungeonId, DateTimeOffset now)
    {
        if (expected == null) return null;
        if (UnlimitedEntries) return expected;
        bool isOculus = IsOculusDungeon(dungeonId);
        bool isFiend = !isOculus && IsFiendWarDungeon(dungeonId);
        if (!isOculus && !isFiend) return expected;
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        var root = JsonNode.Parse(state)!.AsObject();
        if (isOculus)
        {
            root["oculus_daily"] = counts.OculusDaily + 1;
            root["oculus_weekly"] = counts.OculusWeekly + 1;
            root["oculus_reward_weekly"] = counts.OculusRewardWeekly + 1;
        }
        else
        {
            root["fiend_daily"] = counts.FiendDaily + 1;
            root["fiend_weekly"] = counts.FiendWeekly + 1;
        }
        return CommitCharacterState(expected, root.ToJsonString());
    }

    // Oculus settlement reward quota. Entry counts were already taken at start
    // (PlanSpecialRun), so a clear only moves the REWARD counter — this is what
    // used to never happen: op46 skipped RecordDungeonClear for every special
    // dungeon, so oculus_reward_weekly stayed 0 forever. Returns the saved row,
    // or null when the save lost the race; granted=false means the quota for
    // this period is already used up (row returned unchanged, not an error).
    //   mode 3 (abyss): daily special reward, cap 1/day (oculus_abyss_reward_daily).
    //   mode 2 (single): weekly boss reward, cap 1 (theoculus.etc comment, unverified).
    //   modes 0/6: weekly flip reward, cap 2.
    public CharRow RecordOculusReward(CharRow expected, ushort mode, DateTimeOffset now, out bool granted)
    {
        var plan = PlanOculusReward(expected, mode, now, out granted);
        return granted ? CommitCharacterState(expected, plan.StateJson) : plan;
    }

    private CharRow PlanOculusReward(CharRow expected, ushort mode, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        if (UnlimitedEntries) { granted = true; return expected; }
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        var root = JsonNode.Parse(state)!.AsObject();
        if (mode == 3)
        {
            if (counts.OculusAbyssRewardDaily >= 1) return expected;
            root["oculus_abyss_reward_daily"] = counts.OculusAbyssRewardDaily + 1;
        }
        else
        {
            int cap = mode == 2 ? 1 : 2;
            if (counts.OculusRewardWeekly >= cap) return expected;
            root["oculus_reward_weekly"] = counts.OculusRewardWeekly + 1;
        }
        granted = true;
        return expected with { StateJson = root.ToJsonString() };
    }

    // Exile final-map settlement boss-reward quota (cap 2/week). Consumed at
    // settlement (op46), which is the claim point in this implementation —
    // S100 reserves at final-boss death and commits at claim; there is no
    // frozen-reward pool here (dungeonspecialreward.etc not available), so
    // reservation and commit collapse into this one call. Returns the saved
    // row, or null when the save lost the race; granted=false means the
    // weekly quota is already used up (row returned unchanged, not an error).
    public CharRow RecordExileBossReward(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        if (UnlimitedEntries) { granted = true; return expected; }
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        var root = JsonNode.Parse(state)!.AsObject();
        if (counts.ExileBossRewardWeekly >= ExileRun.WeeklyBossRewardCap) return expected;
        root["exile_boss_reward_weekly"] = counts.ExileBossRewardWeekly + 1;
        granted = true;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    // Black Crow weekly settlement reward quota (cap 2/week, 521/663 only).
    public CharRow RecordBlackCrowReward(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        if (UnlimitedEntries) { granted = true; return expected; }
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        var root = JsonNode.Parse(state)!.AsObject();
        if (counts.BlackCrowRewardWeekly >= BlackCrowRun.WeeklyRewardCap) return expected;
        root["blackcrow_reward_weekly"] = counts.BlackCrowRewardWeekly + 1;
        granted = true;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    // Black Crow final-reward daily quota (cap 1/day, 521/663 only).
    public CharRow RecordBlackCrowFinal(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        if (UnlimitedEntries) { granted = true; return expected; }
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        var root = JsonNode.Parse(state)!.AsObject();
        if (counts.BlackCrowFinalDaily >= BlackCrowRun.FinalRewardDailyCap) return expected;
        root["blackcrow_final_daily"] = counts.BlackCrowFinalDaily + 1;
        granted = true;
        return CommitCharacterState(expected, root.ToJsonString());
    }

    // Black Crow daily-dungeon special flip (one per dungeon per day, 522-525).
    // granted=false means this dungeon's flip was already used today.
    public CharRow RecordBlackCrowDailyFlip(CharRow expected, uint dungeonId, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        string key = dungeonId switch
        {
            BlackCrowRun.DailyRuined => "blackcrow_daily_522",
            BlackCrowRun.DailyLosChest => "blackcrow_daily_523",
            BlackCrowRun.DailyFear => "blackcrow_daily_524",
            BlackCrowRun.DailyDespair => "blackcrow_daily_525",
            _ => null,
        };
        if (key == null) return expected;
        if (UnlimitedEntries) { granted = true; return expected; }
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out _);
        var root = JsonNode.Parse(state)!.AsObject();
        if (ReadCount(root, key) >= 1) return expected;
        root[key] = 1;
        granted = true;
        return CommitCharacterState(expected, root.ToJsonString());
    }
}
