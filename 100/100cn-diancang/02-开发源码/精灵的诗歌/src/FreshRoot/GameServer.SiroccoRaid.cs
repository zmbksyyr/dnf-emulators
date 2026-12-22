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
        // The dedicated channel must not fall through to a different raid on denied entry.
        if (RaidAdmission.CountTickets(s.Selected,true)==0 && !IsSpecialChannel(s,113)) return false;
        await _partyGate.WaitAsync();
        try
        {
            // Existing recruiting rosters remain intact if admission fails.
            var party = s.PartyId==0 && s.Anton==null ? new[]{s} : RaidStartMembers(s);
            bool leader = party.Length > 0 && party[0] == s;
            bool waiting = party.All(p => p.Phase == "Town");
            if (!leader || !waiting || party.Length < 1 || party.Length > SiroccoDungeons.MemberMax)
            {
                await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "sirocco-start-members667");
                return true;
            }
            var now = DateTimeOffset.UtcNow;
            var admission=PrepareRaid(party,true,now);
            if (admission==null)
            {
                await SendAsync(stream,s,1,ackOp,Packets.Fail(20),"sirocco-start-ticket-or-quota");
                return true;
            }
            var run = new SiroccoRun((uint)s.Selected.Id, now) {Admission=admission};
            for (int i = 0; i < party.Length; i++)
            {
                if (party[i].PartyId==0)
                    party[i].PartyId=_parties.Join(0,party[i].Account,(uint)party[i].Selected.Id).PartyId;
                party[i].Sirocco = run;
                party[i].SiroccoRewards = Array.Empty<(uint, uint)>();
                party[i].SpecialRunKind = SiroccoDungeons.Kind;
                party[i].SpecialRunPartyId = party[i].PartyId;
                party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
                party[i].SpecialPartyMode = 0;
            }
            RaidTitleProgress.BeginSirocco(run,s,party,_parties);
            _log.Write($"DIAG sirocco-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} phase=1 expires={run.ExpiresAt:o}");
            await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "sirocco-start-ack667");
            foreach (var p in party)
            {
                long left = RaidAdmission.CountTickets(p.Selected,true);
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
        bool changed=s.Sirocco.MarkCleared(s.DungeonId, now);
        ReserveCompletedStage(s);
        if (!changed) return;
        _log.Write($"DIAG sirocco-clear party={s.PartyId} raid={s.Sirocco.Id} dungeon={s.DungeonId} phase={s.Sirocco.Phase} inBreak={s.Sirocco.InBreak} finished={s.Sirocco.Finished}");
        foreach (var member in SpecialMembers(s))
        {
            await SendAsync(member.Stream, member, 0, 583, s.Sirocco.TimerPacket(now), "sirocco-clear-timer597");
            if (s.Sirocco.Finished)
                await SendAsync(member.Stream, member, 0, 588, s.Sirocco.ResultPacket(true), "sirocco-clear-result602");
        }
    }

    // CN100 phase rewards. Only prepare a card after a real phase transition.
    private CharRow GrantSiroccoRaidLoot(GameSession s)
    {
        s.SiroccoRewards = [];
        var run = s.Sirocco;
        if (run == null || !SiroccoDungeons.IsRaidDungeon(s.DungeonId)) return null;
        bool first = run.FirstExit==s.DungeonId && !run.Failed;
        bool final = run.CompletedAt(s.DungeonId) && run.FlipEligible;
        if (!first && !final)
        {
            s.FreeCardClaimed = true;
            s.CardEquipment = 0;
            return s.Selected;
        }
        var row=SaveRaidFlip(s,final);
        _log.Write($"DIAG sirocco-settle id={s.Selected.Id} dungeon={s.DungeonId} final={final} items={s.SiroccoRewards.Length}");
        return row;
    }
}
