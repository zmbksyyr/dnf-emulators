using System;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow SpendGrowthEntry(CharRow row, uint dungeon, out int used, out string reason)
    {
        used = 0;
        reason = "requirements";
        if (row == null || row.Level < 100 || !GrowthDungeons.Rules.TryGetValue(dungeon, out var rule))
            return null;
        var state = GetBladeSong(row.AccountId);
        reason = "bound-character";
        if (state.CharId <= 0) return null;
        var bound = state.CharId == row.Id ? row : FindCharacter(state.CharId);
        if (bound == null || bound.AccountId != row.AccountId || bound.Level < 100) return null;

        // 账号每图独立，按国服 06:00 重置，时钟回拨不能重置次数。
        string today = DungeonCountsDay(DateTimeOffset.UtcNow);
        if (string.CompareOrdinal(today, state.GrowthEntryDay) > 0)
        {
            state.GrowthEntries = new();
            state.GrowthEntryDay = today;
        }
        reason = "daily-limit";
        if (state.GrowthEntries == null) return null;
        state.GrowthEntries.TryGetValue(dungeon, out used);
        if (used < 0 || used >= rule.DailyLimit) return null;

        // [event required item] 与 [required item] 是两种可用卡，每次总计只扣一张。
        // 优先消耗角色自用卡，缺少时再用账号绑定卡。早期收进消耗品栏的卡也可用。
        var bag = GetInventory(row);
        int index = bag.FindIndex(i => i.ItemId == 490025849 && i.Count > 0 && !LockedInBag(row, i.Slot));
        if (index < 0) index = bag.FindIndex(i => i.ItemId == 490025850 && i.Count > 0 && !LockedInBag(row, i.Slot));
        reason = "card";
        if (index < 0) return null;
        var card = bag[index];
        if (bag.FindAll(i => i.Slot == card.Slot).Count != 1) return null;
        if (card.Count == 1) bag.RemoveAt(index);
        else bag[index] = (card.Slot, card.ItemId, card.Count - 1);
        var paid = row with { StateJson = WithInventory(row.StateJson, bag) };
        state.GrowthEntries[dungeon] = used + 1;
        reason = "save";
        if (!CommitBladeSong(state, row, paid)) return null;
        used++;
        reason = "";
        return paid;
    }
}
