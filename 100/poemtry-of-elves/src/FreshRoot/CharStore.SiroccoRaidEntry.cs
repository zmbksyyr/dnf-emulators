using System;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Sirocco Raid (kind 10): daily entry cap 1, weekly clear cap 2 (Thursday 06:00 reset).
    public CharRow RecordSiroccoRaidEntry(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        var plan = PlanSiroccoRaidEntry(expected, now);
        if (plan == null) return expected;
        granted = true;
        return CommitCharacterState(expected, plan);
    }
    private string PlanSiroccoRaidEntry(CharRow expected, DateTimeOffset now) {
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        if (!UnlimitedEntries && (counts.SiroccoRaidDaily >= SiroccoDungeons.DailyEntryCap || counts.SiroccoRaidWeekly >= SiroccoDungeons.WeeklyClearCap))
            return null;
        var root = JsonNode.Parse(state)!.AsObject();
        if (!UnlimitedEntries) root["sirocco_raid_daily"] = counts.SiroccoRaidDaily + 1;
        return root.ToJsonString();
    }

    public CharRow RecordSiroccoRaidClear(CharRow expected, DateTimeOffset now, out bool granted, string rewardKey=null, (uint Item,uint Count)[] rewards=null, int gold=0)
    {
        granted = false;
        if (expected == null) return null;
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        if (!UnlimitedEntries && counts.SiroccoRaidWeekly >= SiroccoDungeons.WeeklyClearCap)
            return expected;
        var root = JsonNode.Parse(state)!.AsObject();
        if (!UnlimitedEntries) root["sirocco_raid_weekly"] = counts.SiroccoRaidWeekly + 1;
        granted = true;
        return SaveRaidReservation(expected, root, rewardKey, rewards, gold);
    }
}
