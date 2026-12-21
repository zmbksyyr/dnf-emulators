using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 消耗背包槽位中的 1 件指定道具，返回扣减后的状态（失败返回 null）。
    private static string? WithoutSlotItem(CharRow row, int slot, long itemId)
    {
        var inv = GetInventory(row);
        int i = inv.FindIndex(x => x.Slot == slot && x.ItemId == itemId && x.Count > 0);
        if (i < 0) return null;
        var item = inv[i];
        inv.RemoveAt(i);
        if (item.Count > 1) inv.Add((slot, itemId, item.Count - 1));
        return WithInventory(row.StateJson, inv);
    }

    // 成长加速作战 490025819 物品栏扩展券：扣 1 张并推进 inventory_expansion_stage
    // （每级 +8 格，PVF [explain]：每个角色最多可以使用 3 个）。
    public CharRow? UseInventoryExpansionTicket(CharRow expected, int slot, long itemId)
    {
        if (expected == null || itemId != 490025819) return null;
        int stage = GetExpansionStage(expected);
        if (stage >= 3) return null;
        string? state = WithoutSlotItem(expected, slot, itemId);
        if (state == null) return null;
        return CommitCharacterState(expected, WithExpansionStage(state, stage + 1));
    }

    // 成长加速作战 110 银质金库升级工具：个人金库低于银质（stage<2，即不足 40 格）时提升到 40 格。
    public CharRow? UseSilverCargoTool(CharRow expected, int slot, long itemId)
    {
        if (expected == null || itemId != 110) return null;
        if (GetCargoStage(expected) >= 2) return null;
        string? state = WithoutSlotItem(expected, slot, itemId);
        if (state == null) return null;
        return CommitCharacterState(expected, WithCargoStage(state, 2));
    }

    // 成长加速作战 490025879 升级券 (Lv50~99)：使用后等级 +1（上限 99，经验补到该等级起始值）。
    public CharRow? UseLevelUpTicket(CharRow expected, int slot, long itemId)
    {
        if (expected == null || itemId != 490025879) return null;
        if (expected.Level < 50 || expected.Level >= 99) return null;
        int next = expected.Level + 1;
        string? state = WithoutSlotItem(expected, slot, itemId);
        if (state == null) return null;
        return CommitCharacterState(expected, WithExpAndLevel(state, TotalExpForLevel(next), next), level: next);
    }
}
