using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    public const long WisdomBuffPotionItem = 490708540;
    public const int WisdomBuffEntries = 5;

    public sealed record WisdomBuffState(int Remaining, long ResetAt, long UsedAtMs);

    // 与 110 一致：每日凌晨 6 点（UTC+8）初始化剩余次数。
    public static long NextWisdomBuffReset(long nowUnix)
    {
        var offset = TimeSpan.FromHours(8);
        var local = DateTimeOffset.FromUnixTimeSeconds(nowUnix).ToOffset(offset);
        var reset = new DateTimeOffset(local.Year, local.Month, local.Day, 6, 0, 0, offset);
        if (local >= reset) reset = reset.AddDays(1);
        return reset.ToUnixTimeSeconds();
    }

    public static WisdomBuffState? ReadWisdomBuffState(CharRow? row)
    {
        if (row == null) return null;
        try
        {
            using var doc = JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty("wisdom_buff", out var obj) || obj.ValueKind != JsonValueKind.Object) return null;
            int remaining = obj.TryGetProperty("remaining", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetInt32() : 0;
            long resetAt = obj.TryGetProperty("reset_at", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt64() : 0;
            long usedAtMs = obj.TryGetProperty("used_at_ms", out var u) && u.ValueKind == JsonValueKind.Number ? u.GetInt64() : 0;
            if (resetAt <= 0 || remaining < 0 || remaining > WisdomBuffEntries) return null;
            return new WisdomBuffState(remaining, resetAt, usedAtMs);
        }
        catch { return null; }
    }

    public static int WisdomBuffRemaining(CharRow? row, long nowUnix)
    {
        var state = ReadWisdomBuffState(row);
        if (state == null || nowUnix >= state.ResetAt) return 0;
        return Math.Clamp(state.Remaining, 0, WisdomBuffEntries);
    }

    // 使用智慧的引导Buff药剂：消耗 1 个，获得 5 次单人智慧的引导增益，次日 6 点重置。
    public CharRow? ActivateWisdomBuff(CharRow expected, int slot, long nowUnix, long nowMs, out string reason)
    {
        reason = "";
        if (expected.Level < 96) { reason = "level too low"; return null; }
        var inv = GetInventory(expected);
        int at = inv.FindIndex(i => i.Slot == slot && i.ItemId == WisdomBuffPotionItem && i.Count > 0);
        if (at < 0) { reason = "potion missing"; return null; }
        var state = ReadWisdomBuffState(expected);
        int remaining = state != null && nowUnix < state.ResetAt ? Math.Clamp(state.Remaining, 0, WisdomBuffEntries) : 0;
        if (remaining > 0) { reason = "still has unused entries"; return null; }
        if (state != null && state.UsedAtMs > 0 && nowMs >= state.UsedAtMs && nowMs - state.UsedAtMs < 60000)
        { reason = "cooldown"; return null; }
        var src = inv[at];
        if (src.Count <= 1) inv.RemoveAt(at); else inv[at] = (src.Slot, src.ItemId, src.Count - 1);
        long resetAt = NextWisdomBuffReset(nowUnix);
        string json = WithInventoryThen(expected.StateJson, inv, root =>
        {
            root["wisdom_buff"] = new JsonObject
            {
                ["remaining"] = WisdomBuffEntries,
                ["reset_at"] = resetAt,
                ["used_at_ms"] = nowMs
            };
        });
        var saved = CommitCharacterState(expected, json);
        if (saved == null) reason = "persist failed";
        return saved;
    }

    // 入场智慧的引导时原子扣除 18 个时间引导石并消耗 8 疲劳（最低需 1 点）；仅单人且增益有效时扣 1 次增益。
    public (CharRow? Row, bool Boosted, int Remaining) SpendWisdomEntry(CharRow expected, bool solo, long nowUnix)
    {
        int fatigue = GetFatigue(expected);
        if (fatigue < 1) return (null, false, 0);
        var inv = GetInventory(expected);
        if (inv.Where(i => WisdomStoneIds.Contains(i.ItemId)).Sum(i => i.Count) < 18) return (null, false, 0);
        long left = 18;
        foreach (var item in inv.Where(i => WisdomStoneIds.Contains(i.ItemId)).OrderBy(i => i.ItemId == 10312874 ? 1 : 0).ThenBy(i => i.Slot).ToArray())
        {
            long take = Math.Min(left, item.Count);
            int at = inv.IndexOf(item);
            if (item.Count > take) inv[at] = (item.Slot, item.ItemId, item.Count - take); else inv.RemoveAt(at);
            left -= take;
            if (left == 0) break;
        }
        var state = ReadWisdomBuffState(expected);
        int before = state != null && nowUnix < state.ResetAt ? Math.Clamp(state.Remaining, 0, WisdomBuffEntries) : 0;
        bool boosted = solo && before > 0;
        int remaining = boosted ? before - 1 : before;
        string json;
        if (boosted)
        {
            json = WithInventoryThen(expected.StateJson, inv, root =>
            {
                var obj = root["wisdom_buff"] as JsonObject ?? new JsonObject();
                obj["remaining"] = remaining;
                obj["reset_at"] = state!.ResetAt;
                obj["used_at_ms"] = state.UsedAtMs;
                root["wisdom_buff"] = obj;
            });
        }
        else
        {
            json = WithInventory(expected.StateJson, inv);
        }
        json = WithFatigue(json, Math.Max(0, fatigue - 8));
        var saved = CommitCharacterState(expected, json);
        return (saved, boosted && saved != null, saved == null ? 0 : remaining);
    }
}
