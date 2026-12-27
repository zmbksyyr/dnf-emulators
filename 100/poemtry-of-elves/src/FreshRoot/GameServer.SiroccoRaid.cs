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
    //   867 RAID_REQUEST_RAID_MEMBERS.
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
                await SendRaidClockAsync(s,now);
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
        }
        return false;
    }

    private async Task<bool> StartSiroccoRaidAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town") { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-phase667"); return true; }
        if (s.Sirocco != null) { await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-active667"); return true; }
        // 仅当玩家持有对应模式的入场材料时接管 op667，避免抢占奥兹玛/普雷 op667：
        // 普通模式 净化之圣物 (10316036)，引导/小队模式 小型净化之圣物 (10316916)。
        long ticketItem = RaidEntryTicket(s);
        long ownTickets = CharStore.GetInventory(s.Selected).Where(i => i.ItemId == ticketItem).Sum(i => i.Count);
        if (ownTickets < SiroccoDungeons.EntryCostCount) return false;
        await _partyGate.WaitAsync();
        try
        {
            if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
            var party = RaidStartMembers(s);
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
                if (!_store.UnlimitedEntries && (counts.SiroccoRaidDaily >= SiroccoDungeons.DailyEntryCap || counts.SiroccoRaidWeekly >= SiroccoDungeons.WeeklyClearCap))
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-count667");
                    _log.Write($"DIAG sirocco-start-count party={s.PartyId} char={p.Selected.Id} daily={counts.SiroccoRaidDaily} weekly={counts.SiroccoRaidWeekly}");
                    return true;
                }
                if (CharStore.GetInventory(p.Selected).Where(i => i.ItemId == ticketItem).Sum(i => i.Count) < SiroccoDungeons.EntryCostCount)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-cost667");
                    _log.Write($"DIAG sirocco-start-cost party={s.PartyId} char={p.Selected.Id} item={ticketItem}");
                    return true;
                }
            }
            var rows = _store.StartRaidParty(party.Select(p => p.Selected).ToArray(), 10, now, party.Select(_ => ticketItem).ToArray());
            if (rows == null) {
                await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "siroccoraid-start-entry667");
                return true;
            }
            var run = new SiroccoRun((uint)s.Selected.Id, now)
            {
                TrialMode = party.Length == 1 && s.SpecialPartyMode is 2 or 5 or 6,
                SquadMode = party.Length == 1 && s.SpecialPartyMode == 5
            };
            run.Link.Start(party, _parties);
            for (int i = 0; i < party.Length; i++)
            {
                party[i].RaidDraw=null;
                party[i].TrialFacts.Clear();
                party[i].Sirocco = run;
                party[i].SiroccoRewards = Array.Empty<(uint, uint)>();
                party[i].SpecialRunKind = SiroccoDungeons.Kind;
                party[i].SpecialRunPartyId = party[i].PartyId;
                party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
                party[i].SpecialPartyMode = 0;
                ApplyTicketRow(party[i], rows[i]);
            }
            _log.Write($"DIAG sirocco-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
            await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "sirocco-start-ack667");
            foreach (var p in party)
            {
                long left = CharStore.GetInventory(p.Selected).Where(i => i.ItemId == ticketItem).Sum(i => i.Count);
                await SendAsync(p.Stream, p, 0, 585, SiroccoRun.CostPacket((ushort)p.Selected.Id, true, left), "sirocco-start-cost599");
                await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "sirocco-start-prepare595");
                if(ackOp!=658)await SendRaidClockAsync(p,now); // C658 refreshes after N578.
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
        var run = s.Sirocco;
        byte phaseBefore = run.Phase;
        bool wasFinished = run.Finished, wasInBreak = run.InBreak;
        int elapsed = (int)Math.Max(0, (now - run.PhaseStartedAt).TotalSeconds);
        if (!run.MarkCleared(s.DungeonId, now)) return;
        _log.Write($"DIAG sirocco-clear party={s.PartyId} raid={run.Id} dungeon={s.DungeonId} phase={run.Phase} inBreak={run.InBreak} finished={run.Finished}");
        foreach(var p in SpecialMembers(s).Where(p=>p.Phase=="Dungeon" && p.DungeonId==s.DungeonId && p.Sirocco==s.Sirocco))
            run.Credit(p.Selected.Id,s.DungeonId);
        bool phase1Done = !wasFinished && phaseBefore == 1 && !wasInBreak &&
            (run.InBreak || (run.TrialMode && SiroccoDungeons.IsPhase1Final(s.DungeonId)));
        bool phase2Done = !wasFinished && run.Finished;
        if (phase1Done) await SettleRaidStageAsync(s, 1, false, elapsed);
        if (phase2Done) await SettleRaidStageAsync(s, 2, true, elapsed);
        await RefreshRaidClocksAsync(s,now);
    }

    // op46 结算: 现代团本的阶段奖励统一由 N588/N587 翻牌结算发放，
    // 这里只保留副本通关状态，不再走普通地下城的自由翻牌/自动入包。
    private Task<CharRow> GrantSiroccoRaidLootAsync(Stream stream, GameSession s)
    {
        s.SiroccoRewards = Array.Empty<(uint, uint)>();
        var run = s.Sirocco;
        if (run == null || !SiroccoDungeons.IsRaidDungeon(s.DungeonId)) return Task.FromResult(s.Selected);
        s.CardEquipment = 0;
        s.FreeCardClaimed = true;
        _log.Write($"DIAG sirocco-settle-raid-stage id={s.Selected?.Id} dungeon={s.DungeonId} phase={run.Phase} draw={s.RaidDraw!=null}");
        return Task.FromResult(s.Selected);
    }
}
