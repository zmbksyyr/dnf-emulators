using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    public const int PrionPotionEntries = 5;
    public static readonly HashSet<long> PrionPotionItems = new() { 490709559, 490709690, 490709751, 490710356 };
    public static bool IsPrionPotionItem(long itemId) => PrionPotionItems.Contains(itemId);

    // 普利昂追击药水状态（每日 06:00 重置）：state_json.prion_potion={remaining,reset_at,used_at_ms}
    public static (int Remaining, long ResetAt, long UsedAtMs) ReadPrionPotionState(CharRow? row, long nowUnix)
    {
        if (row == null) return (0, 0, 0);
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty("prion_potion", out var obj) || obj.ValueKind != JsonValueKind.Object)
                return (0, 0, 0);
            int remaining = obj.TryGetProperty("remaining", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : 0;
            long resetAt = obj.TryGetProperty("reset_at", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt64() : 0;
            long usedAt = obj.TryGetProperty("used_at_ms", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetInt64() : 0;
            if (resetAt <= 0 || nowUnix >= resetAt) return (0, 0, usedAt);
            return (Math.Clamp(remaining, 0, PrionPotionEntries), resetAt, usedAt);
        }
        catch { return (0, 0, 0); }
    }

    public static int PrionPotionRemaining(CharRow? row, long nowUnix) => ReadPrionPotionState(row, nowUnix).Remaining;

    // 使用 1 个普利昂追击药水：仅城镇、Lv100、无剩余次数、60 秒冷却；获得 5 次裂缝注视者普利昂概率翻倍。
    public CharRow? ActivatePrionPotion(CharRow expected, int slot, long nowUnix, long nowMs, out string reason)
    {
        reason = "";
        if (expected == null) return null;
        if (expected.Level < 100) { reason = "level too low"; return null; }
        var inv = GetInventory(expected);
        int at = inv.FindIndex(i => i.Slot == slot && IsPrionPotionItem(i.ItemId) && i.Count > 0);
        if (at < 0) { reason = "potion missing"; return null; }
        var state = ReadPrionPotionState(expected, nowUnix);
        if (state.Remaining > 0) { reason = "still has unused entries"; return null; }
        if (state.UsedAtMs > 0 && nowMs >= state.UsedAtMs && nowMs - state.UsedAtMs < 60000)
        { reason = "cooldown"; return null; }
        var src = inv[at];
        if (src.Count <= 1) inv.RemoveAt(at); else inv[at] = (src.Slot, src.ItemId, src.Count - 1);
        long resetAt = NextWisdomBuffReset(nowUnix);
        string json = WithInventoryThen(expected.StateJson, inv, root =>
        {
            root["prion_potion"] = new JsonObject
            {
                ["remaining"] = PrionPotionEntries,
                ["reset_at"] = resetAt,
                ["used_at_ms"] = nowMs
            };
        });
        var saved = CommitCharacterState(expected, json);
        if (saved == null) reason = "persist failed";
        return saved;
    }

    // 进入裂缝注视者（仅单人）时消耗 1 次；写入当前已修改的 JsonObject。
    internal bool ConsumePrionPotionEntry(JsonObject root, long nowUnix, out int remaining)
    {
        remaining = 0;
        try
        {
            if (root["prion_potion"] is not JsonObject obj) return false;
            int cur = obj["remaining"]?.GetValue<int>() ?? 0;
            long resetAt = obj["reset_at"]?.GetValue<long>() ?? 0;
            if (resetAt <= 0 || nowUnix >= resetAt || cur <= 0) return false;
            remaining = Math.Clamp(cur - 1, 0, PrionPotionEntries);
            obj["remaining"] = remaining;
            root["prion_potion"] = obj;
            return true;
        }
        catch { return false; }
    }
}
