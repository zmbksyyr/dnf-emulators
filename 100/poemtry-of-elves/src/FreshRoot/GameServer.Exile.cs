using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// 流放者山脉 (S100 协议行为参考, 见 exile-s100-behavior-20261207.md).
// op1816 START_MT_RANGE_OF_EXILE: 请求空 (0 字节), 模式取自队伍快照 Mode.
// 成功回 1 字节 [0x01]; 失败回 3 字节 [0, U16 LE 错误码] — S100 各失败码的
// U16 值未查到, 这里沿用本服已有的 Packets.Fail(20)/Fail(22) 形状.
// 次数/疲劳在 Start 时一次性扣 (PlanExileRun): 日 1 / 周 3 / 30 疲劳.
public sealed partial class GameServer
{
    // noti 1947 (3 字节): [日已用, 周已用, 周 Boss 奖励已用].
    public static byte[] ExileCounts1947(CharRow row, DateTimeOffset now)
    {
        var c = CharStore.GetDungeonCounts(row, now);
        return new byte[] { (byte)Math.Min(c.ExileDaily, 255), (byte)Math.Min(c.ExileWeekly, 255), (byte)Math.Min(c.ExileBossRewardWeekly, 255) };
    }

    private async Task SendExileCounts1947Async(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        await SendAsync(stream, s, 0, 1947, ExileCounts1947(s.Selected, DateTimeOffset.UtcNow), "exile-counts1947");
    }

    private async Task SendExileProgressAsync(Stream stream, GameSession s)
    {
        if (s.Exile == null)
        {
            await SendAsync(stream, s, 0, 1948, ExileRun.EmptyProgressPacket(), "exile-progress1948-empty");
            return;
        }
        await SendAsync(stream, s, 0, 1948, s.Exile.ProgressPacket(DateTimeOffset.UtcNow), "exile-progress1948");
    }

    private async Task StartExileAsync(Stream stream, GameSession s, string remote, byte[] body)
    {
        await _partyGate.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow;
            // 已有战役: 活着 (Countdown/Active) -> 重放成功 [0x01], 不再扣费;
            // 已终结 (Completed/Failed) -> 释放旧战役, 重新开始 (重新扣费).
            // S100 的终结态拒绝 (EXILE_CAMPAIGN_TERMINAL) 是为了等未领的冻结奖励
            // 领完; 这里没有冻结奖励池 (dungeonspecialreward.etc 未查到),
            // 所以终结态直接释放重开, 不设领取门.
            if (s.Exile != null)
            {
                if (!s.Exile.IsTerminal)
                {
                    await SendAsync(stream, s, 1, 1816, new byte[] { 1 }, "exile-start-replay1816");
                    _log.Write($"DIAG exile-start-replay id={s.Selected?.Id} phase={s.Exile.Phase}");
                    return;
                }
                _log.Write($"DIAG exile-start-release-terminal id={s.Selected?.Id} phase={s.Exile.Phase}");
                s.Exile = null;
                s.SpecialRunPartyId = 0; s.SpecialRunKind = 0; s.SpecialRunMembers = 0;
            }
            if (s.Selected == null || s.Account == null)
            {
                await SendAsync(stream, s, 1, 1816, Packets.Fail(20), "exile-start-nochar1816");
                return;
            }
            // 无队伍 -> 在流放者频道 (group 105, type 72) 自动建单人队, mode 0.
            if (s.PartyId == 0)
            {
                if (SpecialPartyKind(s) != 7)
                {
                    await SendAsync(stream, s, 1, 1816, Packets.Fail(20), "exile-start-nochannel1816");
                    _log.Write($"DIAG exile-start-nochannel id={s.Selected.Id} town={s.Town}/{s.Area}");
                    return;
                }
                s.SpecialPartyMode = 0;
                s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
                _parties.SetCapacity(s.PartyId, 1);
                _log.Write($"DIAG exile-start-solo-party id={s.Selected.Id} party={s.PartyId}");
            }
            var party = SpecialMembers(s);
            bool leader = party.Length > 0 && party[0] == s;
            // 全员同频道 (kind 7) + 城镇状态 + 在等候区 (Town 93/Area 0) + 无进行中副本.
            bool waiting = party.Length > 0 && party.All(p => p.Phase == "Town" && p.Town == 93 && p.Area is 0 or 1 or 2 && p.SpecialRunPartyId == 0 && p.GamePort == s.GamePort);
            ushort mode = s.SpecialPartyMode;
            if (mode == 0 && party.Length > 1) { mode = 2; _log.Write($"DIAG exile-start-mode-party id={s.Selected.Id} members={party.Length} mode=2"); }
            bool sizeOk = mode == 0 ? party.Length == 1 : party.Length is >= 1 and <= 4;
            if (SpecialPartyKind(s) != 7 || !leader || !waiting || mode is not (0 or 2 or 6) || !sizeOk)
            {
                await SendAsync(stream, s, 1, 1816, Packets.Fail(20), "exile-start-invalid1816");
                _log.Write($"DIAG exile-start-invalid id={s.Selected.Id} kind={SpecialPartyKind(s)} leader={leader} waiting={waiting} mode={mode} members={party.Length} states=[{string.Join(",", party.Select(p => $"{p.Selected?.Id}:{p.Phase}/{p.Town}/{p.Area}/port{p.GamePort}/run{p.SpecialRunPartyId}"))}]");
                return;
            }
            if (party.Any(p => p.Selected == null || p.Selected.Level < 100))
            {
                await SendAsync(stream, s, 1, 1816, Packets.Fail(20), "exile-start-level1816");
                _log.Write($"DIAG exile-start-level party={s.PartyId} levels=[{string.Join(",", party.Select(p => p.Selected?.Level))}]");
                return;
            }
            var rows = _store.StartExileParty(party.Select(p => p.Selected).ToArray(), mode, now);
            if (rows == null)
            {
                await SendAsync(stream, s, 1, 1816, Packets.Fail(22), "exile-start-no-entry1816");
                _log.Write($"DIAG exile-start-no-entry party={s.PartyId} mode={mode} members={party.Length}");
                return;
            }
            var run = new ExileRun(mode, now);
            for (int i = 0; i < party.Length; i++)
            {
                party[i].Exile = run;
                ApplyTicketRow(party[i], rows[i]);
                party[i].SpecialRunPartyId = s.PartyId;
                party[i].SpecialRunKind = 7;
                party[i].SpecialRunMembers = party.Length;
                party[i].SpecialPartyMode = mode;
            }
            _log.Write($"DIAG exile-start-accepted party={s.PartyId} mode={mode} members={party.Length} fatigue={ExileRun.FatigueCost} startsAt={run.StartsAt:o} expiresAt={run.ExpiresAt:o}");
            await SendAsync(stream, s, 1, 1816, new byte[] { 1 }, "exile-start-accepted1816");
            foreach (var p in party)
            {
                await TownBurstAsync(p.Stream, p);
                await SendAsync(p.Stream, p, 0, 9, NativePartyInfo(p), "exile-start-party9");
            }
        }
        finally { _partyGate.Release(); }
    }

    // op39 Boss 房清完时调用 (GameServer.cs Boss-clear 分支): 标记本图已清,
    // 按解锁链放开下一图; 清掉 495 则战役 Completed. 全员广播 1948.
    private async Task MarkExileClearAsync(GameSession s)
    {
        if (s.SpecialRunKind != 7 || s.Exile == null) return;
        var run = s.Exile;
        if (!run.IsCleared(s.DungeonId) && run.FindMap(s.DungeonId) != null)
        {
            bool completed = run.MarkCleared(s.DungeonId);
            run.ActiveDungeon = 0;
            run.ActiveBattle = Guid.Empty;
            _log.Write($"DIAG exile-clear id={s.Selected?.Id} dungeon={s.DungeonId} completed={completed} phase={run.Phase}");
            foreach (var member in SpecialMembers(s))
                await SendExileProgressAsync(member.Stream, member);
        }
    }

    // op46 结算 (GrantOculusLootAsync 的模式: 先占奖励配额, 再发物品, 再 op14).
    // 只有最终图 495 有奖励: 周 Boss 奖励配额 (2/周) + 50% 概率发
    // 黑夜符文原石 10317422 x5 (A 报告 §6.2 已验证). 非最终图只返回原行
    // (清图标记已在 op39 的 MarkExileClearAsync 里做完).
    // 符文抽奖 (16/9/10 个) 与通关权重池冻结未实现: 符文池是 PVF
    // JewelRewardPool、权重表是 etc/dungeonspecialreward.etc, 均未查到.
    private async Task<CharRow> GrantExileLootAsync(Stream stream, GameSession s)
    {
        if (s.DungeonId != ExileRun.MapExtinction || s.Exile == null || s.Exile.Phase != ExileRun.PhaseCompleted)
        {
            _log.Write($"DIAG exile-settle-nonfinal id={s.Selected?.Id} dungeon={s.DungeonId} phase={s.Exile?.Phase}");
            return s.Selected;
        }
        var row = _store.RecordExileBossReward(s.Selected, DateTimeOffset.UtcNow, out bool granted);
        if (row == null)
        {
            _log.Write($"DIAG exile-reward-save-failed id={s.Selected?.Id} dungeon={s.DungeonId}");
            return null;
        }
        if (!granted)
        {
            _log.Write($"DIAG exile-reward-quota id={s.Selected?.Id} dungeon={s.DungeonId}");
            return s.Selected;
        }
        // 50% 概率发黑夜符文原石 x5; 另一半什么都不发 (配额已占, 与 S100
        // "Boss 死亡时占配额、掉落进战斗掉落槽" 的语义一致: 配额占了, 掉落可能为空).
        if (Random.Shared.Next(2) != 0)
        {
            _log.Write($"DIAG exile-settle-no-ore id={s.Selected?.Id} dungeon={s.DungeonId} roll=miss");
            return row;
        }
        const long item = 10317422L;
        const long count = 5L;
        var before = CharStore.GetInventory(row);
        var loot = _store.GrantDungeonLoot(row, $"exile-settle:{s.DungeonEnteredAt.UtcTicks}:{s.DungeonId}", new System.Collections.Generic.List<(long, long)> { (item, count) });
        if (loot == null)
        {
            _log.Write($"DIAG exile-reward-full id={s.Selected?.Id} dungeon={s.DungeonId} item={item} count={count}");
            return row;
        }
        ApplyTicketRow(s, loot);
        var next = CharStore.GetInventory(loot).FirstOrDefault(i => i.ItemId == item && !before.Contains(i));
        if (next.ItemId == item)
            await SendAsync(stream, s, 0, 14, Packets.UpdateItem14(next.Slot, next.ItemId, next.Count), "exile-settle-reward14");
        _log.Write($"DIAG exile-settle-reward id={s.Selected?.Id} dungeon={s.DungeonId} item={item} count={count}");
        foreach (var member in SpecialMembers(s))
            await SendExileProgressAsync(member.Stream, member);
        return loot;
    }
}
