using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 希洛克攻坚战 (kind 10) — 对齐官网 a20200922version/index.html 与 Ozma/Prey 共享团本协议:
    //   cmd 667 START_RAID (消耗净化之圣物 10316036 x1, 0 疲劳, 日 1 / 周 2, Lv100+, 1-16 人)
    //   cmd 668 SET_RAID_WAITING / 669 REJOIN_RAID / 670 RAID_MANAGER_WORK /
    //   662 RAID_DO_BEHAVIOR / 663 RAID_SET_SYMBOL / 696 RAID_MONSTER_HP /
    //   867 RAID_REQUEST_RAID_MEMBERS / 1353 REQUEST_RAID_INFO.
    //   noti 594 (waiting), 595 (PREPARE_START_RAID), 597 (TIMER), 599 (COST), 602 (RESULT).
    private async Task<bool> HandleSiroccoRaidAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
    {
        if (op == 667) return await StartSiroccoRaidAsync(stream, s, body);
        if (s.Sirocco == null) return false;
        var now = DateTimeOffset.UtcNow;
        s.Sirocco.Tick(now);
        switch (op)
        {
            case 668:
                await SendAsync(stream, s, 1, op, Packets.Ack(), "sirocco-waiting-ack668");
                await SendAsync(stream, s, 0, 580, new byte[2], "sirocco-waiting-modify594");
                _log.Write($"DIAG sirocco-waiting id={s.Selected?.Id} raid={s.Sirocco.Id}");
                return true;
            case 669:
            {
                if (body.Length < 4 || BitConverter.ToUInt32(body, 0) != s.Sirocco.Id)
                {
                    await SendAsync(stream, s, 1, op, Packets.Fail(20), "sirocco-rejoin-mismatch669");
                    return true;
                }
                await SendAsync(stream, s, 1, op, Packets.Ack(), "sirocco-rejoin-ack669");
                await SendAsync(stream, s, 0, 581, Array.Empty<byte>(), "sirocco-rejoin-prepare595");
                await SendAsync(stream, s, 0, 583, s.Sirocco.TimerPacket(now), "sirocco-rejoin-timer597");
                _log.Write($"DIAG sirocco-rejoin id={s.Selected?.Id} raid={s.Sirocco.Id}");
                return true;
            }
            case 670:
            {
                if (body.Length < 12 || BitConverter.ToUInt32(body, 0) != 0 || BitConverter.ToUInt32(body, 4) != (uint)(s.Selected?.Id ?? 0) || BitConverter.ToUInt32(body, 8) != 0)
                {
                    await SendAsync(stream, s, 1, op, Packets.Fail(20), "sirocco-manager-invalid670");
                    return true;
                }
                await SendAsync(stream, s, 1, op, Packets.Ack(), "sirocco-manager-ack670");
                return true;
            }
            case 662:
                if (s.Phase != "Dungeon") { await SendAsync(stream, s, 1, op, Packets.Fail(20), "sirocco-behavior-outside662"); return true; }
                await SendAsync(stream, s, 1, op, Packets.Ack(), "sirocco-behavior-ack662");
                return true;
            case 663:
                if (s.Phase != "Dungeon" || body.Length < 12) { await SendAsync(stream, s, 1, op, Packets.Fail(20), "sirocco-symbol-outside663"); return true; }
                s.Sirocco.Symbols[BitConverter.ToUInt32(body, 4)] = body[8];
                await SendAsync(stream, s, 1, op, Packets.Ack(), "sirocco-symbol-ack663");
                return true;
            case 696:
                if (s.Phase != "Dungeon") { await SendAsync(stream, s, 1, op, Packets.Fail(20), "sirocco-monsterhp-outside696"); return true; }
                await SendAsync(stream, s, 1, op, Packets.Ack(), "sirocco-monsterhp-ack696");
                return true;
            case 867:
                await SendAsync(stream, s, 1, op, Packets.Ack(), "sirocco-members-ack867");
                return true;
            case 1353:
                await SendAsync(stream, s, 1, op, Packets.Ack(), "sirocco-info-ack1353");
                return true;
        }
        return false;
    }

    private async Task<bool> StartSiroccoRaidAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-phase667"); return true; }
        if (s.Sirocco != null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-active667"); return true; }
        // 仅当玩家持有 净化之圣物 (10316036) 时接管 op667, 避免抢占奥兹玛/普雷 op667.
        long ownTickets = CharStore.GetInventory(s.Selected).Where(i => i.ItemId == SiroccoDungeons.EntryCostItem).Sum(i => i.Count);
        if (ownTickets < SiroccoDungeons.EntryCostCount) return false;
        await _partyGate.WaitAsync();
        try
        {
            if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
            var party = SpecialMembers(s);
            bool leader = party.Length > 0 && party[0] == s;
            bool waiting = party.All(p => p.Phase == "Town");
            if (!leader || !waiting || party.Length < (s.SpecialPartyMode is 2 or 5 or 6 ? 1 : 2) || party.Length > SiroccoDungeons.MemberMax)
            {
                await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-members667");
                return true;
            }
            var now = DateTimeOffset.UtcNow;
            foreach (var p in party)
            {
                if (p.Selected == null || p.Selected.Level < SiroccoDungeons.MinLevel)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-level667");
                    return true;
                }
                var counts = CharStore.GetDungeonCounts(p.Selected, now);
                if (counts.SiroccoRaidDaily >= SiroccoDungeons.DailyEntryCap || counts.SiroccoRaidWeekly >= SiroccoDungeons.WeeklyClearCap)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-count667");
                    _log.Write($"DIAG sirocco-start-count party={s.PartyId} char={p.Selected.Id} daily={counts.SiroccoRaidDaily} weekly={counts.SiroccoRaidWeekly}");
                    return true;
                }
                if (CharStore.GetInventory(p.Selected).Where(i => i.ItemId == SiroccoDungeons.EntryCostItem).Sum(i => i.Count) < SiroccoDungeons.EntryCostCount)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-cost667");
                    return true;
                }
            }
            var rows = new CharRow[party.Length];
            for (int i = 0; i < party.Length; i++)
            {
                var paid = _store.SpendItem(party[i].Selected, SiroccoDungeons.EntryCostItem, SiroccoDungeons.EntryCostCount);
                if (paid == null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "sirocco-start-spend667"); return true; }
                var entered = _store.RecordSiroccoRaidEntry(paid, now, out bool granted);
                if (entered == null || !granted) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "sirocco-start-entry667"); return true; }
                rows[i] = entered;
            }
            var run = new SiroccoRun((uint)s.Selected.Id, now);
            for (int i = 0; i < party.Length; i++)
            {
                party[i].Sirocco = run;
                party[i].SiroccoRewards = Array.Empty<(uint, uint)>();
                party[i].SpecialRunKind = SiroccoDungeons.Kind;
                party[i].SpecialRunPartyId = s.PartyId;
                party[i].SpecialRunMembers = party.Length;
                party[i].SpecialPartyMode = 0;
                ApplyTicketRow(party[i], rows[i]);
            }
            _log.Write($"DIAG sirocco-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
            await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "sirocco-start-ack667");
            foreach (var p in party)
            {
                long left = CharStore.GetInventory(p.Selected).Where(i => i.ItemId == SiroccoDungeons.EntryCostItem).Sum(i => i.Count);
                await SendAsync(p.Stream, p, 0, 585, SiroccoRun.CostPacket((ushort)p.Selected.Id, true, left), "sirocco-start-cost599");
                await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "sirocco-start-prepare595");
                await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "sirocco-start-timer597");
                await SendDungeonCountsAsync(p.Stream, p);
            }
            return true;
        }
        finally { _partyGate.Release(); }
    }

    // op39 Boss 房清完时调用: 推进阶段 (一阶段阻截终图 -> 5 分钟等待 -> 二阶段讨伐终图 -> 团本通关).
    private async Task MarkSiroccoClearAsync(GameSession s)
    {
        if (s.SpecialRunKind != SiroccoDungeons.Kind || s.Sirocco == null) return;
        var now = DateTimeOffset.UtcNow;
        if (!s.Sirocco.MarkCleared(s.DungeonId, now)) return;
        _log.Write($"DIAG sirocco-clear party={s.PartyId} raid={s.Sirocco.Id} dungeon={s.DungeonId} phase={s.Sirocco.Phase} inBreak={s.Sirocco.InBreak} finished={s.Sirocco.Finished}");
        foreach (var member in SpecialMembers(s))
        {
            await SendAsync(member.Stream, member, 0, 583, s.Sirocco.TimerPacket(now), "sirocco-clear-timer597");
            if (s.Sirocco.Finished)
                await SendAsync(member.Stream, member, 0, 588, s.Sirocco.ResultPacket(true), "sirocco-clear-result602");
        }
    }

    // op46 结算 (官网 a20200922version/index.html):
    //   一阶段阻截终图: 紫英花瓣 (10316031) 3~4 + 时间引导石 (10312874) 10~20
    //   二阶段讨伐终图 (需通关 >= 2 图, 记录每周通关 +1):
    //     紫英花瓣 (10316031) 12~20 + 精巧的紫英花瓣 (10316032) 3~5 + 时间引导石 (10312874) 20~40
    //     + 8% 概率 无形残香 (10316033) x1
    //   存入 s.SiroccoRewards, 保留玩家手动翻牌 (op71) 领取!
    private async Task<CharRow> GrantSiroccoRaidLootAsync(Stream stream, GameSession s)
    {
        s.SiroccoRewards = Array.Empty<(uint, uint)>();
        var run = s.Sirocco;
        if (run == null || !SiroccoDungeons.IsRaidDungeon(s.DungeonId)) return s.Selected;
        bool isP1Final = SiroccoDungeons.IsPhase1Final(s.DungeonId);
        bool isP2Final = SiroccoDungeons.IsPhase2Final(s.DungeonId);
        if (!isP1Final && !isP2Final)
        {
            s.FreeCardClaimed = true;
            s.CardEquipment = 0;
            return s.Selected;
        }
        var now = DateTimeOffset.UtcNow;
        CharRow row = s.Selected;
        var list = new List<(uint Item, uint Count)>();
        if (isP1Final)
        {
            list.Add((10316031u, (uint)Random.Shared.Next(3, 5))); // 紫英花瓣 3~4
            list.Add((10312874u, (uint)Random.Shared.Next(10, 21))); // 时间引导石 10~20
        }
        else if (isP2Final)
        {
            if (!run.FlipEligible)
            {
                s.FreeCardClaimed = true;
                s.CardEquipment = 0;
                _log.Write($"DIAG sirocco-settle-ineligible id={s.Selected?.Id} cleared={run.Cleared.Count}");
                return s.Selected;
            }
            row = _store.RecordSiroccoRaidClear(s.Selected, now, out bool granted);
            if (row == null) return null;
            if (!granted)
            {
                s.FreeCardClaimed = true;
                s.CardEquipment = 0;
                _log.Write($"DIAG sirocco-settle-quota id={s.Selected?.Id}");
                return s.Selected;
            }
            ApplyTicketRow(s, row);
            list.Add((10316031u, (uint)Random.Shared.Next(12, 21))); // 紫英花瓣 12~20
            list.Add((10316032u, (uint)Random.Shared.Next(3, 6)));  // 精巧的紫英花瓣 3~5
            list.Add((10312874u, (uint)Random.Shared.Next(20, 41))); // 时间引导石 20~40
            if (Random.Shared.Next(100) < 8)
                list.Add((10316033u, 1u)); // 无形残香 x1 (8% 大奖)
        }
        s.SiroccoRewards = list.ToArray();
        s.CardEquipment = 0;
        s.FreeCardClaimed = false; // 保持玩家手动翻牌!
        _log.Write($"DIAG sirocco-settle-prepared id={s.Selected?.Id} dungeon={s.DungeonId} items=[{string.Join(",", s.SiroccoRewards.Select(r => $"{r.Item}x{r.Count}"))}]");
        return row;
    }
}
