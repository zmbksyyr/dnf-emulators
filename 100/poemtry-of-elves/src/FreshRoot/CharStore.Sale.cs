using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Validate the complete request against one snapshot, then commit slots and gold together.
    public static bool TryPrepareSale(CharRow row, IReadOnlyList<(byte List, ushort Slot, uint Count)> lines,
        out string state, out long total, out string detail)
    {
        state = row.StateJson;
        total = 0;
        detail = "";
        if (lines.Count == 0) return false;
        var bag = GetInventory(row);
        var seen = new HashSet<int>();
        var sold = new List<string>();
        var gold = GetGold(row);
        foreach (var (list, slot, count) in lines)
        {
            if (list != 0 || slot < 3 || count == 0 || !seen.Add(slot)) return false;
            int index = bag.FindIndex(x => x.Slot == slot);
            if (index < 0) return false;
            var item = bag[index];
            if (item.Count < count || item.ItemId is >=490009752 and <=490009792) return false;
            bool gear = IsKnownEquipment(item.ItemId);
            int unit = gear ? EquipmentMetadata.SellPrice(item.ItemId) : 10;
            if (unit <= 0 || (gear && count != 1)) return false;
            long credit = (long)unit * count;
            if (credit > int.MaxValue - gold - total) return false;
            total += credit;
            sold.Add($"{slot}:{item.ItemId}x{count}@{unit}");
            if (item.Count > count)
                bag[index] = (slot, item.ItemId, item.Count - count);
            else
            {
                bag.RemoveAt(index);
                if (gear)
                    state = WithoutChangeAbility(WithoutDurability(WithoutUnsealed(state, slot), slot), slot);
            }
        }
        detail = string.Join(",", sold);
        state = WithGold(ForgetMissingCraft(WithInventory(state, bag), bag), gold + (int)total);
        return true;
    }

    internal CharRow CommitSale(CharRow expected, string state) => CommitCharacterState(expected, state);
}
