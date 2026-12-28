using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static class AvatarLooks
{
    private const string Key = "avatar_looks";

    // 克隆装扮（含普通/稀有/神器）按 PVF 的 [item category] `clear avatar` 识别；
    // 神器目录保留为兜底，PVF 不可用时行为与改动前一致。
    private static bool CanCopy(long id) =>
        EquipmentCatalog.IsCloneAvatar(id) ||
        (UniqueAvatars.Parts.TryGetValue(id, out var part) && part.Season == 0);

    // 解析"该穿戴件应显示的外观"：普通件用自身；克隆件沿它已保存的绑定取真正款式。
    private static bool TryVisual(JsonNode beforeRoot, JsonArray source, int slot,
        out long visual, out int period, out long purchasedAt)
    {
        visual = source[1]!.GetValue<long>();
        period = source[2]!.GetValue<int>();
        purchasedAt = source[3]!.GetValue<long>();
        if (!CanCopy(visual)) return true;
        if ((beforeRoot[Key] as JsonObject)?[slot.ToString()] is not JsonArray { Count: 5 } binding) return false;
        if (binding[0]?.GetValue<long>() != visual || binding[1]?.GetValue<long>() != purchasedAt) return false;
        visual = binding[2]!.GetValue<long>();
        period = binding[3]!.GetValue<int>();
        purchasedAt = binding[4]!.GetValue<long>();
        return !CanCopy(visual);
    }

    // The combat renderer rebuilds both the local and party actors from the
    // primary item ID. Match the roster projection. This is a wire-only copy:
    // abilities, expiration, sockets and the real equipped clone are unchanged.
    // Walk rows before dye blocks are inserted. Sockets vary per slot.
    internal static void FillActor(byte[] packet, CharRow row)
    {
        if (packet.Length < 134 || packet[0] != 1 || !row.StateJson.Contains(Key, StringComparison.Ordinal)) return;
        var looks = new Dictionary<int, uint>();
        foreach (var (slot, visual) in Resolve(row)) looks[slot] = visual;
        if (looks.Count == 0) return;
        int at = 134;
        for (int i = 0; i < packet[133] && at + 123 <= packet.Length && packet[at] <= 10; i++)
        {
            int slot = packet[at];
            if (looks.TryGetValue(slot, out var source) && CanCopy(BitConverter.ToUInt32(packet, at + 1)))
            {
                BitConverter.TryWriteBytes(packet.AsSpan(at + 1, 4), source);
                BitConverter.TryWriteBytes(packet.AsSpan(at + 14, 4), source);
            }
            at += Packets.ActorAvatarRowLength(packet, at);
        }
    }

    // Capture the outgoing instance in the same transaction that moves it
    // back to the bag. Slot numbers change during sorting, so never store one.
    internal static string OnChange(string before, string after, int slot)
    {
        var root = JsonNode.Parse(after)!.AsObject();
        var looks = root[Key] as JsonObject ?? new JsonObject();
        var key = slot.ToString();
        bool removed = looks.Remove(key);
        static JsonArray? Worn(JsonNode state, int at) =>
            (state["worn_avatars"] as JsonArray)?.OfType<JsonArray>()
                .FirstOrDefault(a => a.Count >= 5 && a[0]?.GetValue<int>() == at);
        var target = Worn(root, slot);
        if (target != null && CanCopy(target[1]!.GetValue<long>()))
        {
            var beforeRoot = JsonNode.Parse(before)!;
            var source = Worn(beforeRoot, slot);
            if (source != null && source[1]!.GetValue<long>() != target[1]!.GetValue<long>() &&
                TryVisual(beforeRoot, source, slot, out long visual, out int period, out long purchasedAt))
            {
                looks[key] = new JsonArray(target[1]!.DeepClone(), target[3]!.DeepClone(),
                    visual, period, purchasedAt);
                if (looks.Parent == null) root[Key] = looks;
                return root.ToJsonString();
            }
        }
        if (!removed) return after;
        if (looks.Count == 0) root.Remove(Key);
        return root.ToJsonString();
    }

    public static IEnumerable<(int Slot,uint Visual)> Resolve(CharRow row)
        => Sources(row).Select(x => (x.Slot,x.Visual));

    // N1437 uses the client's combined address space (12 worn slots before the bag).
    public static byte[] CloneSources(CharRow row)
    {
        byte[] data = S100LogBytes.Town1437.ToArray();
        foreach (var (slot, _, source) in Sources(row))
            if (source is >=0 and <65523)
                BitConverter.TryWriteBytes(data.AsSpan(2+3*slot,2),(ushort)(12+source));
        return data;
    }

    private static IEnumerable<(int Slot,uint Visual,int Bag)> Sources(CharRow row)
    {
        if (!row.StateJson.Contains(Key,StringComparison.Ordinal)) yield break;
        if (JsonNode.Parse(row.StateJson)?[Key] is not JsonObject looks) yield break;
        var bag = CharStore.GetAvatarInventory(row);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var item in CharStore.GetWornAvatars(row))
        {
            if(item.Slot is <0 or 9 or >10 || !CanCopy(item.ItemId) ||
               looks[item.Slot.ToString()] is not JsonArray { Count: 5 } binding ||
               binding[0]?.GetValue<long>()!=item.ItemId || binding[1]?.GetValue<long>()!=item.PurchasedAt)
                continue;
            long visual = binding[2]!.GetValue<long>();
            if (visual<=0 || visual>=uint.MaxValue || CanCopy(visual) || CharStore.AvatarWornSlot(visual)!=item.Slot) continue;
            var source=bag.FirstOrDefault(a=>a.ItemId==visual && a.Period==binding[3]!.GetValue<int>() &&
                a.PurchasedAt==binding[4]!.GetValue<long>() && AvatarOptionRules.CanWear(row,visual,a.Ability) &&
                Packets.AvatarExpiry(a.Period,a.PurchasedAt,now).AvatarValue!=uint.MaxValue);
            if(source.ItemId==visual) yield return (item.Slot,(uint)visual,source.Slot);
        }
    }
}
