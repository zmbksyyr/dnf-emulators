using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 商城优惠券扣减：从指定背包槽位消耗 count 个 couponTemplate，返回扣减后的存档与剩余数量。
    internal (CharRow? Row, long Remaining) ConsumeInventorySlot(string accountId, int charId, int slot, long itemId, int count)
    {
        if (count <= 0) return (null, 0);
        CharRow? row = FindCharacter(charId);
        if ((object)row == null || row.AccountId != accountId) return (null, 0);
        var inventory = GetInventory(row);
        int index = inventory.FindIndex(x => x.Slot == slot && x.ItemId == itemId && x.Count > 0);
        if (index < 0 || inventory[index].Count < count) return (null, 0);
        long remaining = inventory[index].Count - count;
        if (remaining <= 0) inventory.RemoveAt(index);
        else inventory[index] = (slot, itemId, remaining);
        var saved = CommitCharacterState(row, WithInventory(row.StateJson, inventory));
        return (saved, remaining);
    }
}
