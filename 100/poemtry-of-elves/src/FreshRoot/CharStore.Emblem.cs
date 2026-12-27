using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Security.Cryptography;

namespace FreshRoot;

public sealed partial class CharStore
{
    public sealed record EmblemRemaining(int Slot, long Remaining);

    // ---------- 徽章专属背包与徽章槽位持久化 ----------
    public static bool IsEmblemItem(long itemId) => EmblemCatalog.Current.IsEmblem(itemId);

    public static Dictionary<int, byte[]> GetAvatarBagSockets(CharRow row)
    {
        var result = new Dictionary<int, byte[]>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty("avatar_inventory", out var arr) || arr.ValueKind != System.Text.Json.JsonValueKind.Array) return result;
            foreach (var r in arr.EnumerateArray())
            {
                if (r.ValueKind != System.Text.Json.JsonValueKind.Array || r.GetArrayLength() < 7) continue;
                int slot = r[0].GetInt32();
                string? hex = r[6].ValueKind == System.Text.Json.JsonValueKind.String ? r[6].GetString() : null;
                if (!string.IsNullOrEmpty(hex)) result[slot] = Convert.FromHexString(hex);
            }
        }
        catch { }
        return result;
    }

    public static byte[]? GetAvatarBagSocket(CharRow row, int slot) => GetAvatarBagSockets(row).TryGetValue(slot, out var v) ? v : null;

    public static Dictionary<int, byte[]> GetWornAvatarSockets(CharRow row)
    {
        var result = new Dictionary<int, byte[]>();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(row.StateJson);
            if (!doc.RootElement.TryGetProperty("worn_avatars", out var arr) || arr.ValueKind != System.Text.Json.JsonValueKind.Array) return result;
            foreach (var r in arr.EnumerateArray())
            {
                if (r.ValueKind != System.Text.Json.JsonValueKind.Array || r.GetArrayLength() < 6) continue;
                int slot = r[0].GetInt32();
                string? hex = r[5].ValueKind == System.Text.Json.JsonValueKind.String ? r[5].GetString() : null;
                if (!string.IsNullOrEmpty(hex)) result[slot] = Convert.FromHexString(hex);
            }
        }
        catch { }
        return result;
    }

    private static Dictionary<string, List<string>> CollectAvatarSockets(string stateJson)
    {
        var result = new Dictionary<string, List<string>>();
        void Add(long itemId, long purchasedAt, string? hex)
        {
            if (string.IsNullOrEmpty(hex)) return;
            string key = $"{itemId}:{purchasedAt}";
            if (!result.TryGetValue(key, out var list)) result[key] = list = new List<string>();
            list.Add(hex);
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(stateJson);
            if (doc.RootElement.TryGetProperty("avatar_inventory", out var bag) && bag.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var r in bag.EnumerateArray())
                    if (r.ValueKind == System.Text.Json.JsonValueKind.Array && r.GetArrayLength() >= 7)
                        Add(r[1].GetInt64(), r[3].GetInt64(), r[6].ValueKind == System.Text.Json.JsonValueKind.String ? r[6].GetString() : null);
            if (doc.RootElement.TryGetProperty("worn_avatars", out var worn) && worn.ValueKind == System.Text.Json.JsonValueKind.Array)
                foreach (var r in worn.EnumerateArray())
                    if (r.ValueKind == System.Text.Json.JsonValueKind.Array && r.GetArrayLength() >= 6)
                        Add(r[1].GetInt64(), r[3].GetInt64(), r[5].ValueKind == System.Text.Json.JsonValueKind.String ? r[5].GetString() : null);
        }
        catch { }
        return result;
    }

    private static string TakeAvatarSocket(Dictionary<string, List<string>> map, long itemId, long purchasedAt)
    {
        string key = $"{itemId}:{purchasedAt}";
        if (!map.TryGetValue(key, out var list) || list.Count == 0) return "";
        string hex = list[0];
        list.RemoveAt(0);
        return hex;
    }

    // 把旧存档中落在其它背包栏的徽章迁入徽章专属背包 289-360。
    public CharRow NormalizeEmblemSlots(CharRow expected)
    {
        if (expected == null) return expected;
        var inv = GetInventory(expected);
        bool changed = false;
        foreach (var item in inv.Where(i => IsEmblemItem(i.ItemId) && (i.Slot < 289 || i.Slot > 360)).ToArray())
        {
            int existing = inv.FindIndex(i => i.ItemId == item.ItemId && i.Slot >= 289 && i.Slot <= 360);
            if (existing >= 0)
            {
                inv[existing] = (inv[existing].Slot, item.ItemId, checked(inv[existing].Count + item.Count));
                inv.Remove(item);
                changed = true;
                continue;
            }
            int target = FirstFreeSlot(inv.Select(i => i.Slot).ToHashSet(), 289, 360);
            if (target < 0) break;
            int at = inv.FindIndex(i => i.Slot == item.Slot);
            inv[at] = (target, item.ItemId, item.Count);
            changed = true;
        }
        return changed ? CommitCharacterState(expected, WithInventory(expected.StateJson, inv)) ?? expected : expected;
    }

    // ---------- 通用库存/属性辅助 ----------
    private static bool TryConsumeInventory(List<(int Slot, long ItemId, long Count)> inv, int slot, long itemId, int count, out long remaining)
    {
        remaining = 0;
        int at = inv.FindIndex(i => i.Slot == slot && i.ItemId == itemId);
        if (at < 0 || inv[at].Count < count) return false;
        var src = inv[at];
        if (src.Count == count) inv.RemoveAt(at); else inv[at] = (src.Slot, src.ItemId, src.Count - count);
        remaining = src.Count - count;
        return true;
    }

    // 把奖励物品加入主背包（徽章自动进 289-360，材料/其它按 CategoryRange），返回每个物品入包后的槽位与本次获得数量。
    private static bool TryAddRewards(List<(int Slot, long ItemId, long Count)> inv, IReadOnlyDictionary<long, long> rewards,
        out List<(int Slot, long Item, long Count)> grants, out string reason)
    {
        grants = new List<(int, long, long)>();
        reason = "";
        var finalGrants = new Dictionary<long, (int Slot, long Granted)>();
        foreach (var (item, amount) in rewards.OrderBy(x => x.Key))
        {
            if (amount <= 0) continue;
            if (amount > int.MaxValue) { reason = "reward count overflow"; return false; }
            int existing = inv.FindIndex(i => i.ItemId == item);
            int slot;
            if (existing >= 0)
            {
                slot = inv[existing].Slot;
                long total = checked(inv[existing].Count + amount);
                if (total > int.MaxValue) { reason = "stack overflow"; return false; }
                inv[existing] = (slot, item, total);
            }
            else
            {
                var range = CategoryRange(item);
                slot = FirstFreeSlot(inv.Select(i => i.Slot).ToHashSet(), range.Start, range.End);
                if (slot < 0) { reason = "inventory full"; return false; }
                inv.Add((slot, item, amount));
            }
            if (finalGrants.TryGetValue(item, out var g)) finalGrants[item] = (slot, checked(g.Granted + amount));
            else finalGrants[item] = (slot, amount);
        }
        grants = finalGrants.OrderBy(x => x.Value.Slot).Select(x => (x.Value.Slot, x.Key, x.Value.Granted)).ToList();
        return true;
    }

    private static string WithInventoryThen(string stateJson, List<(int Slot, long ItemId, long Count)> inv, Action<JsonObject> mutate)
    {
        var root = JsonNode.Parse(WithInventory(stateJson, inv))!.AsObject();
        mutate(root);
        return root.ToJsonString();
    }

    private static JsonArray? FindAvatarRow(JsonObject root, string key, int slot)
    {
        return (root[key] as JsonArray)?.OfType<JsonArray>().FirstOrDefault(r => r.Count >= 1 && r[0] is not null && r[0]!.GetValue<int>() == slot);
    }

    private static int FirstFreeAvatarBagSlot(JsonArray bag)
    {
        var used = bag.OfType<JsonArray>().Where(r => r.Count >= 1 && r[0] is not null).Select(r => r[0]!.GetValue<int>()).ToHashSet();
        for (int i = 0; i < 300; i++) if (!used.Contains(i)) return i;
        return -1;
    }

    public static int SocketMaskFromLabel(string label)
    {
        string t = label.Trim().Trim('`').Trim().ToUpperInvariant();
        if (t.StartsWith("[")) t = t.Substring(1, t.Length - 2).Trim();
        return t switch { "A SOCKET" => 1, "B SOCKET" => 2, "C SOCKET" => 4, "D SOCKET" => 8, "S SOCKET" => 16, "M SOCKET" => 0xFFEF, _ => 0 };
    }

    private static int EquipSocketMask(CharRow row, long item, int socket, out int socketCount, out string reason)
    {
        socketCount = 0; reason = "";
        if (!MedalDaphne.Data.Value.Sockets.TryGetValue(EquipmentAdjustments.Part((uint)item), out var labels) || labels.Length == 0)
        { reason = "equipment has no socket layout"; return 0; }
        socketCount = labels.Length;
        if (socket < 0 || socket >= labels.Length) { reason = "socket index invalid"; return 0; }
        return SocketMaskFromLabel(labels[socket]);
    }

    // ---------- 206 时装修饰开孔（7421） ----------
    public CharRow? DrillAvatarSocket(CharRow expected, int avatarSlot, long template, int sourceSlot, out string reason)
    {
        reason = "";
        var cat = EmblemCatalog.Current;
        var inv = GetInventory(expected);
        if (!inv.Any(i => i.Slot == sourceSlot && i.ItemId == cat.DrillItem && i.Count > 0))
        { reason = "drill item missing"; return null; }
        var row = GetAvatarInventory(expected).FirstOrDefault(a => a.Slot == avatarSlot && a.ItemId == template);
        if (row.ItemId != template || row.Count <= 0) { reason = "avatar target missing"; return null; }
        if (row.Period != 3) { reason = "avatar is not permanent"; return null; }
        var def = cat.GetAvatar(template);
        if (def == null || def.Grade != 3 || def.WornSlot is < 0 or > 7 || def.Sockets.Length is < 1 or > 5)
        { reason = "avatar does not support drilling"; return null; }
        if (GetAvatarBagSockets(expected).TryGetValue(avatarSlot, out var opened) && opened.Any(b => b != 0))
        { reason = "avatar already has sockets"; return null; }
        var sockets = cat.InitialSockets(template);
        string hex = Convert.ToHexString(sockets);
        if (!TryConsumeInventory(inv, sourceSlot, cat.DrillItem, 1, out _)) { reason = "drill item changed"; return null; }
        string state = WithInventoryThen(expected.StateJson, inv, root =>
        {
            var bag = root["avatar_inventory"] as JsonArray;
            var target = FindAvatarRow(root, "avatar_inventory", avatarSlot);
            if (bag == null || target == null) throw new InvalidOperationException("avatar row missing");
            int count = target[4]!.GetValue<int>();
            if (count > 1)
            {
                int free = FirstFreeAvatarBagSlot(bag);
                if (free < 0) throw new InvalidOperationException("avatar bag full");
                var leftover = (JsonArray)target.DeepClone();
                leftover[0] = free;
                leftover[4] = count - 1;
                if (leftover.Count >= 7) leftover[6] = "";
                bag.Add(leftover);
                target[4] = 1;
            }
            while (target.Count < 7) target.Add("");
            target[6] = hex;
        });
        return CommitCharacterState(expected, state);
    }

    // ---------- 201 时装修饰镶嵌 ----------
    public CharRow? EmbedAvatarEmblems(CharRow expected, byte space, int targetSlot,
        (int Slot, long ItemId, int Socket)[] rows, List<EmblemRemaining> remaining, out string reason)
    {
        reason = "";
        remaining.Clear();
        if (space is not (1 or 3) || rows.Length is < 1 or > 5) { reason = "invalid avatar emblem request"; return null; }
        var cat = EmblemCatalog.Current;
        byte[]? sockets;
        if (space == 1)
        {
            var target = GetAvatarInventory(expected).FirstOrDefault(a => a.Slot == targetSlot);
            if (target.ItemId <= 0) { reason = "avatar bag target missing"; return null; }
            if (!GetAvatarBagSockets(expected).TryGetValue(targetSlot, out sockets)) { reason = "avatar has no opened sockets"; return null; }
        }
        else
        {
            var target = GetWornAvatars(expected).FirstOrDefault(a => a.Slot == targetSlot);
            if (target.ItemId <= 0) { reason = "worn avatar target missing"; return null; }
            if (!GetWornAvatarSockets(expected).TryGetValue(targetSlot, out sockets)) { reason = "worn avatar has no opened sockets"; return null; }
        }
        var inv = GetInventory(expected);
        var updated = sockets.ToArray();
        var usedSockets = new HashSet<int>();
        var consumes = new Dictionary<int, (long Item, int Count)>();
        foreach (var row in rows)
        {
            if (row.Socket < 0 || (row.Socket + 1) * 6 > updated.Length) { reason = "socket index out of range"; return null; }
            if (!usedSockets.Add(row.Socket)) { reason = "duplicate socket"; return null; }
            int at = row.Socket * 6;
            int type = BitConverter.ToUInt16(updated, at);
            if (type == 0) { reason = "socket not opened"; return null; }
            // 与 110 一致：已镶嵌的孔位允许用新徽章覆盖，原徽章不返还。
            var src = inv.FirstOrDefault(i => i.Slot == row.Slot);
            var emblem = cat.GetEmblem(src.ItemId);
            if (src.ItemId <= 0 || src.Count <= 0 || emblem == null) { reason = "emblem source missing"; return null; }
            if (!cat.Matches(type, emblem.Mask)) { reason = "emblem color does not match socket"; return null; }
            consumes[row.Slot] = consumes.TryGetValue(row.Slot, out var c)
                ? (c.Item, c.Count + 1) : (src.ItemId, 1);
            BitConverter.GetBytes(checked((int)src.ItemId)).CopyTo(updated, at + 2);
        }
        foreach (var (slot, c) in consumes)
        {
            if (!inv.Any(i => i.Slot == slot && i.ItemId == c.Item && i.Count >= c.Count))
            { reason = "emblem count insufficient"; return null; }
        }
        foreach (var (slot, c) in consumes)
        {
            TryConsumeInventory(inv, slot, c.Item, c.Count, out long left);
            remaining.Add(new EmblemRemaining(slot, left));
        }
        remaining.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        string hex = Convert.ToHexString(updated);
        string state = WithInventoryThen(expected.StateJson, inv, root =>
        {
            if (space == 1)
            {
                var bag = root["avatar_inventory"] as JsonArray;
                var target = FindAvatarRow(root, "avatar_inventory", targetSlot);
                if (bag == null || target == null) throw new InvalidOperationException("avatar row missing");
                int count = target[4]!.GetValue<int>();
                if (count > 1)
                {
                    int free = FirstFreeAvatarBagSlot(bag);
                    if (free < 0) throw new InvalidOperationException("avatar bag full");
                    var leftover = (JsonArray)target.DeepClone();
                    leftover[0] = free;
                    leftover[4] = count - 1;
                    if (leftover.Count >= 7) leftover[6] = "";
                    bag.Add(leftover);
                    target[4] = 1;
                }
                while (target.Count < 7) target.Add("");
                target[6] = hex;
            }
            else
            {
                var target = FindAvatarRow(root, "worn_avatars", targetSlot);
                if (target == null) throw new InvalidOperationException("worn avatar row missing");
                while (target.Count < 6) target.Add("");
                target[5] = hex;
            }
        });
        var saved = CommitCharacterState(expected, state);
        if (saved == null) { reason = "persist failed"; return null; }
        return saved;
    }

    // ---------- 256 徽章合成 ----------
    public CharRow? CompoundEmblems(CharRow expected, (int Slot, long ItemId)[] rows,
        List<(long Item, long Count)> rewards, out string reason)
    {
        reason = "";
        rewards.Clear();
        if (rows.Length is < 2 or > 5) { reason = "compound requires 2..5 inputs"; return null; }
        var cat = EmblemCatalog.Current;
        var inv = GetInventory(expected);
        int? grade = null;
        var consumes = new Dictionary<int, (long Item, int Count)>();
        foreach (var row in rows)
        {
            if (row.Slot < 289 || row.Slot > 360) { reason = "compound source not in emblem bag"; return null; }
            var src = inv.FirstOrDefault(i => i.Slot == row.Slot);
            if (src.ItemId != row.ItemId) { reason = "compound source changed"; return null; }
            var emblem = cat.GetEmblem(src.ItemId);
            if (emblem == null || src.Count <= 0) { reason = "compound source is not an emblem"; return null; }
            grade = grade is null ? emblem.Grade : Math.Min(grade.Value, emblem.Grade);
            consumes[row.Slot] = consumes.TryGetValue(row.Slot, out var c)
                ? (c.Item, c.Count + 1) : (src.ItemId, 1);
        }
        uint? root = cat.RecipeRoot(grade!.Value, rows.Length);
        if (root == null) { reason = "no compound recipe for grade/count"; return null; }
        foreach (var (slot, c) in consumes)
            if (!inv.Any(i => i.Slot == slot && i.ItemId == c.Item && i.Count >= c.Count))
            { reason = "compound count insufficient"; return null; }
        var drawn = new Dictionary<long, long>();
        try { cat.DrawRewards(root.Value, expected, NewEmblemRandom(), drawn); }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException) { reason = ex.Message; return null; }
        foreach (var (slot, c) in consumes) TryConsumeInventory(inv, slot, c.Item, c.Count, out _);
        if (!TryAddRewards(inv, drawn, out _, out reason)) return null;
        var saved = CommitCharacterState(expected, WithInventory(expected.StateJson, inv));
        if (saved == null) { reason = "persist failed"; return null; }
        foreach (var kv in drawn.OrderBy(x => x.Key)) rewards.Add((kv.Key, kv.Value));
        return saved;
    }

    private static Random NewEmblemRandom() => new(RandomNumberGenerator.GetInt32(int.MaxValue));

    // ---------- 202 时装分解 ----------
    public CharRow? DisassembleAvatar(CharRow expected, int slot, long template,
        List<(int Slot, long Item, long Count)> grants, out string reason)
    {
        reason = "";
        grants.Clear();
        var cat = EmblemCatalog.Current;
        var inv = GetInventory(expected);
        var target = GetAvatarInventory(expected).FirstOrDefault(a => a.Slot == slot && a.ItemId == template);
        if (target.ItemId != template || target.Count <= 0) { reason = "avatar disassembly target missing"; return null; }
        if (target.Period != 3) { reason = "only permanent avatars can be disassembled"; return null; }
        if(template==112520005 && ProtectedOutfit(expected,JsonNode.Parse(expected.StateJson)!.AsObject(),slot,template,target.Period,target.PurchasedAt))
        {reason="chest locked or registered";return null;}
        var def = cat.GetAvatar(template);
        if (def == null) { reason = "avatar rules unavailable"; return null; }
        int points = cat.AvatarPoint(def.Grade);
        if (points < 0) { reason = "avatar grade has no disassembly points"; return null; }
        if (GetAvatarBagSockets(expected).TryGetValue(slot, out var sockets))
        {
            for (int at = 0; at + 6 <= sockets.Length; at += 6)
            {
                uint id = BitConverter.ToUInt32(sockets, at + 2);
                if (id == 0 || id == uint.MaxValue) continue;
                var em = cat.GetEmblem((long)id);
                if (em == null) { reason = "embedded emblem unknown"; return null; }
                int ep = cat.EmblemPoint(em.Grade);
                if (ep < 0) { reason = "emblem grade has no disassembly points"; return null; }
                points = checked(points + ep);
            }
        }
        var tier = cat.TierFor(points);
        if (tier == null) { reason = "no disassembly tier for points"; return null; }
        var drawn = new Dictionary<long, long>();
        try
        {
            var rng = NewEmblemRandom();
            foreach (uint booster in tier.Boosters) cat.DrawRewards(booster, expected, rng, drawn);
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException) { reason = ex.Message; return null; }
        if (!TryAddRewards(inv, drawn, out var added, out reason)) return null;
        string state = WithInventoryThen(expected.StateJson, inv, root =>
        {
            var bag = root["avatar_inventory"] as JsonArray;
            var row = FindAvatarRow(root, "avatar_inventory", slot);
            if (bag == null || row == null) throw new InvalidOperationException("avatar row missing");
            int count = row[4]!.GetValue<int>();
            if (count > 1) row[4] = count - 1;
            else {
                bag.Remove(row);
                if (root["avatar_dyes"] is JsonObject dyes) dyes.Remove(slot.ToString());
            }
        });
        var saved = CommitCharacterState(expected, state);
        if (saved == null) { reason = "persist failed"; return null; }
        grants.AddRange(added);
        return saved;
    }

    // ---------- 1788 璀璨徽章升级 ----------
    public CharRow? UpgradeEmbeddedEmblem(CharRow expected, int targetSlot, int socket, int materialSlot, int ticketSlot, out string reason)
    {
        reason = "";
        var cat = EmblemCatalog.Current;
        if (targetSlot < 0 || materialSlot < 0 || ticketSlot < 0 || socket < 0 || socket > 1
            || targetSlot == materialSlot || targetSlot == ticketSlot || materialSlot == ticketSlot)
        { reason = "invalid upgrade slots"; return null; }
        var inv = GetInventory(expected);
        var target = inv.FirstOrDefault(i => i.Slot == targetSlot);
        var material = inv.FirstOrDefault(i => i.Slot == materialSlot);
        var ticket = inv.FirstOrDefault(i => i.Slot == ticketSlot);
        if (target.ItemId <= 0 || material.ItemId <= 0 || ticket.ItemId <= 0) { reason = "upgrade slot empty"; return null; }
        var states = GetCraftState(expected);
        if (!states.TryGetValue(targetSlot, out var state) || state.Item != target.ItemId || state.Emblems == null || state.Emblems.Length <= socket)
        { reason = "target has no embedded emblem"; return null; }
        uint oldEmblem = state.Emblems[socket];
        if (oldEmblem == 0 || oldEmblem == uint.MaxValue) { reason = "target socket is empty"; return null; }
        var materialDef = cat.GetEmblem(material.ItemId);
        if (materialDef == null || material.Count <= 0) { reason = "upgrade material is not an emblem"; return null; }
        if (ticket.ItemId != cat.UpgradeTicket || ticket.Count <= 0) { reason = "upgrade ticket missing"; return null; }
        if (!cat.TryResolveUpgrade(oldEmblem, material.ItemId, out long dest)) { reason = "emblem cannot be upgraded to one destination"; return null; }
        var destDef = cat.GetEmblem(dest);
        if (destDef == null) { reason = "upgrade destination unknown"; return null; }
        int mask = EquipSocketMask(expected, target.ItemId, socket, out _, out reason);
        if (mask == 0) return null;
        if (!cat.Matches(mask, destDef.Mask)) { reason = "upgrade destination color does not match socket"; return null; }
        if (!TryConsumeInventory(inv, materialSlot, material.ItemId, 1, out _)
            || !TryConsumeInventory(inv, ticketSlot, cat.UpgradeTicket, 1, out _))
        { reason = "upgrade consume failed"; return null; }
        var emblems = state.Emblems.ToArray();
        emblems[socket] = checked((uint)dest);
        states[targetSlot] = state with { Emblems = emblems };
        var saved = CommitCharacterState(expected, WithCraftState(WithInventory(expected.StateJson, inv), states));
        if (saved == null) reason = "persist failed";
        return saved;
    }

    // ---------- 907 装备徽章镶嵌 ----------
    public CharRow? EmbedEquipmentEmblems(CharRow expected, int targetSlot,
        (int Slot, long ItemId, int Socket)[] rows, List<EmblemRemaining> remaining, out string reason)
    {
        reason = "";
        remaining.Clear();
        if (rows.Length is < 1 or > 2) { reason = "equipment emblem rows invalid"; return null; }
        var cat = EmblemCatalog.Current;
        var inv = GetInventory(expected);
        var target = inv.FirstOrDefault(i => i.Slot == targetSlot);
        if (target.ItemId <= 0 || target.Count != 1) { reason = "equipment target missing"; return null; }
        var states = GetCraftState(expected);
        if (!states.TryGetValue(targetSlot, out var state) || state.Item != target.ItemId
            || state.Emblems == null || state.Emblems.Length == 0)
        { reason = "equipment sockets not opened"; return null; }
        var values = state.Emblems.ToArray();
        var seen = new HashSet<int>();
        var consumes = new Dictionary<int, (long Item, int Count)>();
        foreach (var row in rows)
        {
            if (row.Socket < 0 || row.Socket >= values.Length || !seen.Add(row.Socket)) { reason = "socket index invalid"; return null; }
            // 与 110 一致：已镶嵌的孔位允许覆盖，原徽章不返还。
            int mask = EquipSocketMask(expected, target.ItemId, row.Socket, out _, out reason);
            if (mask == 0) return null;
            var src = inv.FirstOrDefault(i => i.Slot == row.Slot);
            var emblem = cat.GetEmblem(src.ItemId);
            if (src.ItemId <= 0 || src.Count <= 0 || emblem == null) { reason = "emblem source missing"; return null; }
            if (!cat.Matches(mask, emblem.Mask)) { reason = "emblem color does not match socket"; return null; }
            values[row.Socket] = checked((uint)src.ItemId);
            consumes[row.Slot] = consumes.TryGetValue(row.Slot, out var c) ? (c.Item, c.Count + 1) : (src.ItemId, 1);
        }
        foreach (var (slot, c) in consumes)
            if (!inv.Any(i => i.Slot == slot && i.ItemId == c.Item && i.Count >= c.Count))
            { reason = "emblem count insufficient"; return null; }
        foreach (var (slot, c) in consumes)
        {
            TryConsumeInventory(inv, slot, c.Item, c.Count, out long left);
            remaining.Add(new EmblemRemaining(slot, left));
        }
        remaining.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        states[targetSlot] = state with { Emblems = values };
        var saved = CommitCharacterState(expected, WithCraftState(WithInventory(expected.StateJson, inv), states));
        if (saved == null) reason = "persist failed";
        return saved;
    }

    // V34 普通及活动版镶嵌栏开启装置，均为 [add equipment socket]。不包括皮肤专用道具。
    private static bool TryConsumeSocketDevice(List<(int Slot, long ItemId, long Count)> inv, int slot, out long left)
    {
        left = 0;
        var mat = inv.FirstOrDefault(i => i.Slot == slot);
        return mat.ItemId is (2749124 or 490013850 or 490015868 or 490019044 or 490021847
            or 490022744 or 490023589 or 490024480 or 490025125 or 490025458 or 490025478
            or 490026251 or 490707204 or 490708907 or 490708923 or 490709680 or 490709798
            or 490710928) && TryConsumeInventory(inv, slot, mat.ItemId, 1, out left);
    }

    // ---------- 908 装备开孔 ----------
    public CharRow? OpenEquipmentSocket(CharRow expected, int targetSlot, int materialSlot,
        List<EmblemRemaining> remaining, out string reason)
    {
        reason = "";
        remaining.Clear();
        var inv = GetInventory(expected);
        var target = inv.FirstOrDefault(i => i.Slot == targetSlot);
        if (target.ItemId <= 0 || target.Count != 1) { reason = "equipment target missing"; return null; }
        if (EquipmentMetadata.Rarity(target.ItemId) < 2) { reason = "equipment rarity does not allow sockets"; return null; }
        int count = EquipSocketMask(expected, target.ItemId, 0, out int socketCount, out reason);
        if (count == 0) return null;
        var states = GetCraftState(expected);
        var state = states.GetValueOrDefault(targetSlot) ?? new CraftState(target.ItemId);
        if (state.Item != target.ItemId) state = new CraftState(target.ItemId);
        if (state.Emblems != null && state.Emblems.Length > 0) { reason = "equipment already has sockets"; return null; }
        if (targetSlot == materialSlot || !TryConsumeSocketDevice(inv, materialSlot, out long left))
        { reason = "socket device missing or unsupported"; return null; }
        state = state with { Emblems = Enumerable.Repeat(uint.MaxValue, socketCount).ToArray() };
        states[targetSlot] = state;
        var saved = CommitCharacterState(expected, WithCraftState(WithInventory(expected.StateJson, inv), states));
        if (saved == null) reason = "persist failed";
        else remaining.Add(new EmblemRemaining(materialSlot, left));
        return saved;
    }
}
