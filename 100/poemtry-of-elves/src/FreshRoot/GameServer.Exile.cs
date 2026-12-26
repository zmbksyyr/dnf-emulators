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
    public static byte[] ExileCounts1947(CharRow row, DateTimeOffset now, bool unlimited = false)
    {
        var c = unlimited ? new CharStore.DungeonCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0) : CharStore.GetDungeonCounts(row, now);
        return new byte[] { (byte)Math.Min(c.ExileDaily, 255), (byte)Math.Min(c.ExileWeekly, 255), (byte)Math.Min(c.ExileBossRewardWeekly, 255) };
    }

    private async Task SendExileCounts1947Async(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        await SendAsync(stream, s, 0, 1947, ExileCounts1947(s.Selected, DateTimeOffset.UtcNow, _store.UnlimitedEntries), "exile-counts1947");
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
            // 无队伍 -> 在流放者频道 (group 105, type 72) 自动建单人队, mode 6 (Normal_1p).
            if (s.PartyId == 0)
            {
                if (SpecialPartyKind(s) != 7)
                {
                    await SendAsync(stream, s, 1, 1816, Packets.Fail(20), "exile-start-nochannel1816");
                    _log.Write($"DIAG exile-start-nochannel id={s.Selected.Id} town={s.Town}/{s.Area}");
                    return;
                }
                s.SpecialPartyMode = ExileRun.ModeSolo;
                s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
                _parties.SetCapacity(s.PartyId, 1);
                _log.Write($"DIAG exile-start-solo-party id={s.Selected.Id} party={s.PartyId} mode={s.SpecialPartyMode}");
            }
            var party = SpecialMembers(s);
            bool leader = party.Length > 0 && party[0] == s;
            // 全员同频道 (kind 7) + 城镇状态 + 在夏特利等候区 (Town 93, Area 0/1/2) + 无进行中副本.
            bool waiting = party.Length > 0 && party.All(p => p.Phase == "Town" && p.Town == 93 && p.Area is 0 or 1 or 2 && p.SpecialRunPartyId == 0 && p.GamePort == s.GamePort);
            ushort mode = s.SpecialPartyMode;
            // 普通组队模式 (mode 0): 2-4 人均可开启; 引导/单人模式 (mode 2 / 6): 1 人开启.
            bool sizeOk = mode == ExileRun.ModeNormal ? party.Length is >= 2 and <= 4 : party.Length == 1;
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
                party[i].ExileRewards = Array.Empty<(uint, uint)>();
                party[i].ExileTalismanRewards = Array.Empty<(uint, uint)>();
                ApplyTicketRow(party[i], rows[i]);
                party[i].SpecialRunPartyId = s.PartyId;
                party[i].SpecialRunKind = 7;
                party[i].SpecialRunMembers = party.Length;
                party[i].SpecialPartyMode = mode;
            }
            _log.Write($"DIAG exile-start-accepted party={s.PartyId} mode={mode} members={party.Length} fatigue={ExileRun.FatigueCost} startsAt={run.StartsAt:o} expiresAt={run.ExpiresAt:o}");
            foreach (var p in party) await BattlePassFactAsync(p.Stream, p, 3, ExileRun.FatigueCost);
            await SendAsync(stream, s, 1, 1816, new byte[] { 1 }, "exile-start-accepted1816");
            foreach (var p in party)
            {
                await SendExileCounts1947Async(p.Stream, p);
                await SendExileProgressAsync(p.Stream, p);
                await SendAsync(p.Stream, p, 0, 36, FatiguePacketFor(p), "exile-start-fatigue36");
                await SendAsync(p.Stream, p, 0, 9, NativePartyInfo(p, refresh: true), "exile-start-party9");
            }
        }
        finally { _partyGate.Release(); }
    }

    // 500ms 周期轮询: 倒计时结束 (Countdown->Active) 或超时 (Failed) 自动向全队推送 noti 1948.
    private async Task MaybePublishExileAsync(GameSession s, DateTimeOffset now)
    {
        if (s.SpecialRunKind != 7 || s.Exile == null || s.Selected == null) return;
        var run = s.Exile;
        run.Advance(now);
        if (run.LastPublishedPhase == run.Phase) return;
        run.LastPublishedPhase = run.Phase;
        _log.Write($"DIAG exile-phase-advance party={s.PartyId} phase={run.Phase}");
        foreach (var member in SpecialMembers(s))
            await SendExileProgressAsync(member.Stream, member);
    }

    // op39 Boss 房清完时调用 (GameServer.cs Boss-clear 分支): 标记本图已清,
    // 按解锁链放开下一图; 清掉最终图则战役 Completed. 全员广播 1948.
    private async Task MarkExileClearAsync(GameSession s)
    {
        if (s.SpecialRunKind != 7 || s.Exile == null) return;
        var run = s.Exile;
        if (!run.IsCleared(s.DungeonId) && run.FindMap(s.DungeonId) != null)
        {
            bool completed = run.MarkCleared(s.DungeonId);
            run.LastPublishedPhase = run.Phase;
            run.ActiveDungeon = 0;
            run.ActiveBattle = Guid.Empty;
            _log.Write($"DIAG exile-clear id={s.Selected?.Id} dungeon={s.DungeonId} completed={completed} phase={run.Phase}");
            foreach (var member in SpecialMembers(s))
                await SendExileProgressAsync(member.Stream, member);
        }
    }

    // 流放者山脉最终 Boss (毁灭的安息处) 领主掉落 (官网 a20210121rover/page1.html):
    //   组队模式: 高级~神器符文 x16 + 50% 黑夜符文原石 (10317422) x5
    //   引导/单人模式: 高级~神器符文 x9~10 + 50% 黑夜符文原石 (10317422) x5
    private async Task<bool> SendExileBossDropsAsync(Stream stream, GameSession s, ushort actor)
    {
        if (s.SpecialRunKind != 7 || s.Exile == null || !ExileRun.IsFinalDungeon(s.DungeonId) || !Packets.IsRoomBossActor(s.MapId, actor))
            return false;
        bool isParty = s.Exile.Mode == ExileRun.ModeNormal;
        int runeCount = isParty ? 16 : Random.Shared.Next(9, 11);
        var drawn = EvildomBossRewards.Draw(isParty ? (ushort)0 : (ushort)2, Random.Shared);
        var rewards = drawn.Skip(1).Take(runeCount).ToList(); // 跳过魔界材料, 取纯符文
        if (Random.Shared.Next(2) == 0)
            rewards.Add((10317422L, 5L)); // 黑夜符文原石 x5
        var drops = new System.Collections.Generic.List<DungeonGroundDrop>();
        ushort scene = (ushort)(1000 + s.GroundDrops.Count);
        foreach (var item in rewards)
        {
            uint key = (uint)(70000 + scene);
            var drop = new DungeonGroundDrop(key, scene++, item.Item, item.Count, s.MapId);
            s.GroundDrops[key] = drop;
            drops.Add(drop);
        }
        await SendAsync(stream, s, 0, 38, GroundDeathWithPot(s,actor, 0, drops), "exile-boss-ground38");
        _log.Write($"DIAG exile-boss-ground char={s.Selected?.Id} map={s.MapId} actor={actor} mode={s.Exile.Mode} rows={drops.Count}");
        return true;
    }

    // op46 结算 (官网 a20210121rover/page1.html + Script.pvf etc/dungeonspecialreward.etc):
    //   前 4 张图无翻牌奖励 ([reward card] 0), 不发假装备牌;
    //   最终图 (毁灭的安息处 381/386/2668/495) 占周奖励配额 (2/周), 生成真实翻牌奖励池存入
    //   s.ExileRewards (Noti 35 Group 0) 与 s.ExileTalismanRewards (Noti 35 Group 5),
    //   不预设 FreeCardClaimed, 保留玩家手动翻牌 (op71) 领取!
    private async Task<CharRow> GrantExileLootAsync(Stream stream, GameSession s)
    {
        s.ExileRewards = Array.Empty<(uint, uint)>();
        s.ExileTalismanRewards = Array.Empty<(uint, uint)>();
        if (!ExileRun.IsFinalDungeon(s.DungeonId) || s.Exile == null || s.Exile.Phase != ExileRun.PhaseCompleted)
        {
            s.FreeCardClaimed = true;
            s.CardEquipment = 0;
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
            s.FreeCardClaimed = true;
            s.CardEquipment = 0;
            _log.Write($"DIAG exile-reward-quota id={s.Selected?.Id} dungeon={s.DungeonId}");
            return s.Selected;
        }
        bool isParty = s.Exile.Mode == ExileRun.ModeNormal;
        // 1) 附加随机奖励 (黑夜残息 10317419 + 黑夜圣痕 490023251 + 概率夜蜕/护石礼盒/卡片)
        var mainRewards = new System.Collections.Generic.List<(uint Item, uint Count)>();
        int roll = Random.Shared.Next(10000);
        if (isParty)
        {
            uint remnant = roll < 822 ? 17u : roll < 2572 ? 18u : roll < 4122 ? 19u : roll < 5472 ? 20u : roll < 6472 ? 25u : 17u;
            mainRewards.Add((10317419u, remnant)); // 黑夜残息
            mainRewards.Add((490023251u, remnant)); // 黑夜圣痕
            if (roll >= 6472 && roll < 7472)
                mainRewards.Add((10317908u, 1u)); // 夜蜕 x1
            else if (roll >= 7472 && roll < 7600)
            {
                uint[] molts = { 10u, 25u, 50u, 100u };
                mainRewards.Add((10317908u, molts[Random.Shared.Next(molts.Length)])); // 夜蜕礼盒等价
            }
            else if (roll >= 7600 && roll < 9600)
                mainRewards.Add((10317420u, 1u)); // 珍贵的圣痕护石礼盒 x1
            else if (roll >= 9600)
            {
                uint[] cards = { 10317423u, 10317426u, 10317428u, 10317430u, 10317432u };
                mainRewards.Add((cards[Random.Shared.Next(cards.Length)], 1u)); // 流放者怪物卡片 x1
            }
        }
        else
        {
            uint remnant = roll < 3100 ? 10u : roll < 5500 ? 11u : roll < 6600 ? 12u : roll < 7613 ? 13u : roll < 8513 ? 15u : 10u;
            mainRewards.Add((10317419u, remnant)); // 黑夜残息
            mainRewards.Add((490023251u, remnant)); // 黑夜圣痕
            if (roll >= 8513 && roll < 9113)
                mainRewards.Add((10317908u, 1u));
            else if (roll >= 9113 && roll < 9190)
            {
                uint[] molts = { 10u, 25u, 50u, 100u };
                mainRewards.Add((10317908u, molts[Random.Shared.Next(molts.Length)]));
            }
            else if (roll >= 9190 && roll < 9790)
                mainRewards.Add((10317420u, 1u));
            else if (roll >= 9790)
            {
                uint[] cards = { 10317423u, 10317426u, 10317428u, 10317430u, 10317432u };
                mainRewards.Add((cards[Random.Shared.Next(cards.Length)], 1u));
            }
        }
        // 2) 必定获得圣痕护石 (组队 3~4 个 / 引导单人 2~3 个, 珍贵的圣痕护石礼盒 10317420)
        uint talismanCount = isParty ? (uint)Random.Shared.Next(3, 5) : (uint)Random.Shared.Next(2, 4);
        var talismanRewards = new (uint Item, uint Count)[] { (10317420u, talismanCount) };
        // 同时合并进 Group 0 (翻牌主展示) 与 Group 5 (流放者专属护石展示), 实际发奖时按合并列表只发一次
        mainRewards.Add((10317420u, talismanCount));
        s.ExileRewards = mainRewards.ToArray();
        s.ExileTalismanRewards = talismanRewards;
        s.CardEquipment = 0;
        s.FreeCardClaimed = false; // 保持玩家手动翻牌!
        ApplyTicketRow(s, row);
        await SendExileCounts1947Async(stream, s);
        _log.Write($"DIAG exile-settle-prepared id={s.Selected?.Id} dungeon={s.DungeonId} mode={s.Exile.Mode} items=[{string.Join(",", s.ExileRewards.Select(r => $"{r.Item}x{r.Count}"))}]");
        return row;
    }
}
