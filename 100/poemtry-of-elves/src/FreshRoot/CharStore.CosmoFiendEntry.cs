using System;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 超时空漩涡 (kind 12) 入场与通关次数持久化:
    //   日入场 1 次 (cosmofiend_daily, 每日 06:00 重置), 周通关 2 次 (cosmofiend_weekly, 每周四 06:00 重置).
    public CharRow RecordCosmoFiendEntry(CharRow expected, DateTimeOffset now, out bool granted)
    {
        granted = false;
        if (expected == null) return null;
        var plan = PlanCosmoFiendEntry(expected, now);
        if (plan == null) return expected;
        granted = true;
        return CommitCharacterState(expected, plan);
    }
    private string PlanCosmoFiendEntry(CharRow expected, DateTimeOffset now) {
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        if (!UnlimitedEntries && (counts.CosmoFiendDaily >= CosmoFiendWarRun.DailyEntryCap || counts.CosmoFiendWeekly >= CosmoFiendWarRun.WeeklyClearCap)) return null;
        var root = JsonNode.Parse(state)!.AsObject();
        if (!UnlimitedEntries) root["cosmofiend_daily"] = counts.CosmoFiendDaily + 1;
        return root.ToJsonString();
    }

    public CharRow RecordCosmoFiendClear(CharRow expected, DateTimeOffset now, out bool granted, string rewardKey=null, (uint Item,uint Count)[] rewards=null, int gold=0)
    {
        granted = false;
        if (expected == null) return null;
        string state = NormalizeDungeonCountsState(expected.StateJson, now, out var counts);
        if (!UnlimitedEntries && counts.CosmoFiendWeekly >= CosmoFiendWarRun.WeeklyClearCap) return expected;
        var root = JsonNode.Parse(state)!.AsObject();
        if (!UnlimitedEntries) root["cosmofiend_weekly"] = counts.CosmoFiendWeekly + 1;
        granted = true;
        return SaveRaidReservation(expected, root, rewardKey, rewards, gold);
    }
}
