using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public static class AvatarLooks
{
    private const string Key = "avatar_looks";

    private static bool CanCopy(long id) =>
        UniqueAvatars.Parts.TryGetValue(id, out var part) && part.Season is 0 or 3;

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
            var source = Worn(JsonNode.Parse(before)!, slot);
            if (source != null && source[1]!.GetValue<long>() != target[1]!.GetValue<long>() &&
                !(UniqueAvatars.Parts.TryGetValue(source[1]!.GetValue<long>(),out var part) && part.Season==0))
            {
                looks[key] = new JsonArray(target[1]!.DeepClone(), target[3]!.DeepClone(),
                    source[1]!.DeepClone(), source[2]!.DeepClone(), source[3]!.DeepClone());
                if (looks.Parent == null) root[Key] = looks;
                return root.ToJsonString();
            }
        }
        if (!removed) return after;
        if (looks.Count == 0) root.Remove(Key);
        return root.ToJsonString();
    }

    public static IEnumerable<(int Slot,uint Visual)> Resolve(CharRow row)
    {
        if (!row.StateJson.Contains(Key,StringComparison.Ordinal)) yield break;
        if (JsonNode.Parse(row.StateJson)?[Key] is not JsonObject looks) yield break;
        var bag = CharStore.GetAvatarInventory(row);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var item in CharStore.GetWornAvatars(row))
        {
            if(item.Slot is <0 or >7 || !CanCopy(item.ItemId) ||
               looks[item.Slot.ToString()] is not JsonArray { Count: 5 } binding ||
               binding[0]?.GetValue<long>()!=item.ItemId || binding[1]?.GetValue<long>()!=item.PurchasedAt)
                continue;
            long visual = binding[2]!.GetValue<long>();
            if (visual<=0 || visual>=uint.MaxValue || CharStore.AvatarWornSlot(visual)!=item.Slot) continue;
            if(bag.Any(a=>a.ItemId==visual && a.Period==binding[3]!.GetValue<int>() &&
                a.PurchasedAt==binding[4]!.GetValue<long>() && AvatarOptionRules.CanWear(row,visual,a.Ability) &&
                Packets.AvatarExpiry(a.Period,a.PurchasedAt,now).AvatarValue!=uint.MaxValue))
                yield return (item.Slot,(uint)visual);
        }
    }
}
