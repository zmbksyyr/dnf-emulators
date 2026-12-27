using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 普通特殊副本（根特皇宫/德洛斯矿山/冥域时空/启示之夜/周常等）通关特殊奖励：
    // 剩余次数>0 时按 PVF dungeonspecialreward.etc 的当前难度权重抽 booster，
    // 展开 booster 材料/装备（[smart drop] 额外按 smartdroptable.etc 掷装备），
    // 扣减次数并直接入包、在 N35 奖励组展示（同 Oculus 直接结算模式）。
    private async Task<CharRow> GrantSpecialRewardLootAsync(Stream stream, GameSession s)
    {
        s.SpecialRewards = Array.Empty<(uint, uint)>();
        if (s.Selected == null || !SpecialRewardCatalog.TryGet(s.DungeonId, out var block) || block.Cap <= 0)
            return s.Selected;
        var latest = _store.FindCharacter(s.Selected.Id);
        if (latest != null && latest.AccountId == s.Selected.AccountId) s.Selected = latest;
        var now = DateTimeOffset.UtcNow;
        int remaining = _store.RemainingSpecialReward(s.Selected, s.DungeonId, now);
        if (remaining <= 0)
        {
            _log.Write($"DIAG special-reward-quota char={s.Selected.Id} dungeon={s.DungeonId} remaining=0");
            return s.Selected;
        }
        var rolled = SpecialRewardCatalog.Roll(s.DungeonId, s.DungeonDifficulty, s.Selected.Job, Random.Shared);
        if (rolled.Count == 0)
        {
            _log.Write($"DIAG special-reward-empty char={s.Selected.Id} dungeon={s.DungeonId} difficulty={s.DungeonDifficulty}");
            return s.Selected;
        }
        var quota = _store.ConsumeSpecialReward(s.Selected, s.DungeonId, now);
        if (!quota.Ok || quota.Row == null)
        {
            _log.Write($"DIAG special-reward-save-failed char={s.Selected.Id} dungeon={s.DungeonId}");
            return null;
        }
        if (!quota.Granted)
        {
            _log.Write($"DIAG special-reward-quota char={s.Selected.Id} dungeon={s.DungeonId} remaining={quota.Before}");
            return quota.Row;
        }
        var beforeInv = CharStore.GetInventory(quota.Row);
        var loot = _store.GrantDungeonLoot(quota.Row, $"special-reward:{s.DungeonEnteredAt.UtcTicks}:{s.DungeonId}:{quota.Before}", rolled);
        if (loot == null)
        {
            _log.Write($"DIAG special-reward-full char={s.Selected.Id} dungeon={s.DungeonId} remaining={remaining - 1} items=[{string.Join(",", rolled.Select(x => $"{x.Item}x{x.Count}"))}]");
            return quota.Row;
        }
        ApplyTicketRow(s, loot);
        s.SpecialRewards = rolled.Select(x => ((uint)x.Item, (uint)x.Count)).ToArray();
        s.CardEquipment = 0;
        s.FreeCardClaimed = true;
        var afterInv = CharStore.GetInventory(loot);
        foreach (var changed in afterInv.Where(i => !beforeInv.Contains(i)))
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(changed.Slot, changed.ItemId, changed.Count,
                CharStore.GetUnsealed(loot), CharStore.GetDurability(loot), CharStore.GetItemEnchant(loot)), "special-reward-item14");
        _log.Write($"DIAG special-reward char={s.Selected.Id} dungeon={s.DungeonId} difficulty={s.DungeonDifficulty} remaining={remaining}->{remaining - 1} items=[{string.Join(",", rolled.Select(x => $"{x.Item}x{x.Count}"))}]");
        return loot;
    }
}
