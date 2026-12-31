using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Bag = System.Collections.Generic.List<(int Slot,long ItemId,long Count)>;

namespace FreshRoot;

public sealed partial class CharStore
{
    // A shop purchase is planned against the post-payment copy. Reserve all equipment
    // slots before changing it. The commit below the shop's limit checks is still atomic.
    private static bool TryPlaceShopGrant(CharRow owner, Bag bag, long item, long count,
        bool stackable, out int slot)
    {
        slot = -1;
        if (item <= 0 || count is <= 0 or > int.MaxValue) return false;
        var range = CategoryRange(item);
        bool single = !stackable || range.Start == 9;
        if (single && range.Start != 9) return false; // Special containers handled by caller.
        int last = LastOpenSlot(owner, range);
        if (!single)
        {
            var ranked = owner.StateJson.Contains("EnchantStage", StringComparison.Ordinal)
                ? GetCraftState(owner) : null;
            int at = bag.FindIndex(x => x.ItemId == item && MatchesTab(x.Slot, range)
                && x.Slot <= last && x.Count > 0
                && !(ranked?.GetValueOrDefault(x.Slot)?.EnchantStage > 0));
            if (at >= 0)
            {
                var old = bag[at];
                if (old.Count > int.MaxValue - count) return false;
                slot = old.Slot;
                bag[at] = (slot, item, old.Count + count);
                return true;
            }
        }

        var state = JsonNode.Parse(owner.StateJson)!.AsObject();
        var used = bag.Select(x => x.Slot).ToHashSet();
        var free = Enumerable.Range(range.Start, last - range.Start + 1)
            .Where(x => !used.Contains(x) && !ShopSlotReserved(state, x))
            .Take(single ? (int)count : 1).ToArray();
        if (free.Length != (single ? count : 1)) return false;
        slot = free[0];
        foreach (int target in free) bag.Add((target, item, single ? 1 : count));
        return true;
    }

    private static bool ShopSlotReserved(JsonObject root, int slot) =>
        EpicLocked(root, slot) || new[] { "equipment_craft", "durability", "unsealed", "change_ability" }
            .Any(k => root[k] is JsonObject meta && meta.ContainsKey(slot.ToString()));

    // Old shop saves may have one inventory row with several copies. Leave the
    // original slot and its metadata intact. Copies have no inherited enhancements.
    internal CharRow NormalizeShopEquipment(CharRow expected)
    {
        var bag = GetInventory(expected);
        var stacks = bag.Where(x => x.Slot is >= 9 and <= 64 && x.Count is > 1 and <= 56
            && EquipmentMetadata.WornSlot(x.ItemId) >= 0 && !MedalDaphne.Dedicated(x.ItemId)
            && !IsPetGrant(x.ItemId) && NpcShopCatalog.Current.IsShopGood(x.ItemId)).ToList();
        if (stacks.Count == 0) return expected;
        var root = JsonNode.Parse(expected.StateJson)!.AsObject();
        if (root["inventory"] is not JsonArray rows || rows.Count != bag.Count ||
            bag.Select(x => x.Slot).Distinct().Count() != bag.Count) return expected;
        var used = bag.Select(x => x.Slot).ToHashSet();
        int last = LastOpenSlot(expected, (9,64));
        bool changed = false;
        foreach (var old in stacks)
        {
            if (EpicLocked(root, old.Slot)) continue;
            var source = rows.OfType<JsonArray>().FirstOrDefault(x => x.Count == 3 &&
                x[0]?.ToString() == old.Slot.ToString());
            if (source == null) continue;
            var free = Enumerable.Range(9, last - 8)
                .Where(x => !used.Contains(x) && !ShopSlotReserved(root, x))
                .Take((int)old.Count - 1).ToArray();
            if (free.Length != old.Count - 1) continue;
            source[2] = 1;
            foreach (int target in free)
            {
                used.Add(target);
                rows.Add(new JsonArray(target, old.ItemId, 1));
            }
            changed = true;
        }
        return changed ? CommitCharacterState(expected, root.ToJsonString()) ?? expected : expected;
    }
}
