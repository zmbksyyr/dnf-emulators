#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Plan on the projected row, including previous attachments in this batch.
    // No bag changes are persisted until the mailbox has also been staged.
    internal static CharRow? PlanMailItem(CharRow row, long id, long count, byte[]? raw, out bool specialBag)
    {
        specialBag = false;
        if (id is <= 0 or > int.MaxValue || count is <= 0 or > int.MaxValue) return null;
        string state = row.StateJson;
        if (JadeInventory.IsJade(id) || JadeInventory.IsCompass(id))
        {
            if (count != 1) return null;
            bool compass = JadeInventory.IsCompass(id);
            int slot = compass ? JadeInventory.FreeCompassSlot(row) : JadeInventory.FreeSlot(row, id);
            if (slot < 0) return null;
            try
            {
                state = compass
                    ? JadeInventory.AddCompass(state, slot, id, raw ?? JadeInventory.CreateCompass(id))
                    : JadeInventory.Add(state, slot, id, raw ?? JadeInventory.Create(id, 15));
            }
            catch (InvalidDataException) { return null; }
            return row with { StateJson = state };
        }
        if (MedalDaphne.Dedicated(id))
        {
            var bag = GetMedals(row);
            if (!TryAddMedals(bag, [(id, count)])) return null;
            specialBag = true;
            return row with { StateJson = WithMedals(state, bag) };
        }
        if (IsRune(id) || IsTalisman(id))
        {
            bool rune = IsRune(id);
            var bag = GetTalismanItems(row);
            var used = bag.Select(t => t.Slot).ToHashSet();
            for (int n = 0; n < count; n++)
            {
                int slot = FirstFreeSlot(used, rune ? 80 : 0, rune ? 319 : 79);
                if (slot < 0) return null;
                used.Add(slot);
                bag.Add(new TalismanItem(slot, (uint)id, rune ? new byte[3] : RollTalismanCamps()));
            }
            var root = JsonNode.Parse(state)!.AsObject();
            root["talisman_inventory"] = JsonSerializer.SerializeToNode(bag);
            specialBag = true;
            return row with { StateJson = root.ToJsonString() };
        }
        var items = GetInventory(row);
        if (id is 1 or 42)
        {
            long balance=count;
            foreach(var coin in items.Where(i=>i.ItemId is 1 or 42))
            {
                if(coin.Count<0 || coin.Count>int.MaxValue-balance) return null;
                balance+=coin.Count;
            }
            if(balance>int.MaxValue || items.Any(i=>i.Slot==1 && i.ItemId is not (1 or 42))) return null;
            items.RemoveAll(i=>i.ItemId is 1 or 42);
            items.Add((1,1,balance));
        }
        else
        {
            var range = CategoryRange(id);
            int last = range.Start is 9 or 65 or 121 or 177 or 233
                ? Math.Min(range.End, range.Start + 23 + GetExpansionExtraSlots(row)) : range.End;
            int cap = range.Start == 9 ? 1 : DungeonRewards.StoryStackLimit(id);
            if (cap <= 0) return null;
            long left = count;
            for (int i = 0; cap > 1 && i < items.Count && left > 0; i++)
            {
                var item = items[i];
                if (item.ItemId != id || item.Count < 0 || item.Count >= cap || LockedInBag(row, item.Slot)) continue;
                if (!(item.Slot >= range.Start && item.Slot <= last ||
                    range.Start == 65 && item.Slot is >= 3 and <= 8)) continue;
                long add = Math.Min(left, cap - item.Count);
                items[i] = (item.Slot, id, item.Count + add);
                left -= add;
            }
            var used = items.Select(i => i.Slot).ToHashSet();
            while (left > 0)
            {
                int slot = range.Start == 65 ? FirstFreeSlot(used, 3, 8) : -1;
                if (slot < 0) slot = FirstFreeSlot(used, range.Start, last);
                while (slot >= 0 && LockedInBag(row, slot))
                {
                    used.Add(slot);
                    slot = range.Start == 65 ? FirstFreeSlot(used, 3, 8) : -1;
                    if (slot < 0) slot = FirstFreeSlot(used, range.Start, last);
                }
                if (slot < 0) return null;
                if (range.Start == 9)
                {
                    // Reused slots must not inherit stale affixes from previously
                    // removed equipment, even on historical character snapshots.
                    var root = JsonNode.Parse(state)!.AsObject();
                    if (!ClearBagPosition(root, row, slot, false)) return null;
                    state = root.ToJsonString();
                }
                long add = Math.Min(left, cap);
                items.Add((slot, id, add));
                used.Add(slot);
                left -= add;
            }
        }
        var next = row with { StateJson = WithInventory(state, items) };
        return GetInventory(next).OrderBy(i => i.Slot).SequenceEqual(items.OrderBy(i => i.Slot)) ? next : null;
    }
}
