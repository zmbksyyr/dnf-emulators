using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 超时空漩涡 / 超时空之战 (kind 12) — 共用 S4 团本协议 (667/668/669/670/662/663/696/867/1353).
    // 入场门票: 微型粒子加速器 (10306760) x1, Lv95+, 1-8 人, 日 1 / 周 2, 限时 60 分钟, 单图 4 复活币.
    // 翻牌奖励 (手动 op71):
    //   团本 (291100339 / 291100364): 不渝之咏 (10308807) x100 + 反物质粒子 (10306750) x11-13 (10% 暴击 x20)
    //   引导/单人 (5356 / 5346): 不渝之咏 (10308807) x75 + 反物质粒子 (10306750) x6-9 (10% 暴击 x12)
    //   超时空之战普通 (400000016): 反物质粒子 (10306750) x4-6 + 不渝之咏 (10308807) x50
    private async Task<bool> HandleCosmoFiendWarAsync(Stream stream, GameSession s, string remote, ushort op, byte[] body)
    {
        if (op == 667) return await StartCosmoFiendWarAsync(stream, s, body);
        if (s.CosmoFiend == null) return false;
        var now = DateTimeOffset.UtcNow;
        s.CosmoFiend.Tick(now);
        switch (op)
        {
            case 668:
                await SendAsync(stream, s, 1, op, Packets.Ack(), "cosmofiend-waiting-ack668");
                await SendAsync(stream, s, 0, 580, new byte[2], "cosmofiend-waiting-modify594");
                _log.Write($"DIAG cosmofiend-waiting id={s.Selected?.Id} raid={s.CosmoFiend.Id}");
                return true;
            case 669:
            {
                if (body.Length < 4 || BitConverter.ToUInt32(body, 0) != s.CosmoFiend.Id)
                {
                    await SendAsync(stream, s, 1, op, Packets.Fail(20), "cosmofiend-rejoin-mismatch669");
                    return true;
                }
                await SendAsync(stream, s, 1, op, Packets.Ack(), "cosmofiend-rejoin-ack669");
                await SendAsync(stream, s, 0, 581, Array.Empty<byte>(), "cosmofiend-rejoin-prepare595");
                await SendAsync(stream, s, 0, 583, s.CosmoFiend.TimerPacket(now), "cosmofiend-rejoin-timer597");
                _log.Write($"DIAG cosmofiend-rejoin id={s.Selected?.Id} raid={s.CosmoFiend.Id}");
                return true;
            }
            case 670:
            {
                if (body.Length < 12 || BitConverter.ToUInt32(body, 0) != 0 || BitConverter.ToUInt32(body, 4) != (uint)(s.Selected?.Id ?? 0) || BitConverter.ToUInt32(body, 8) != 0)
                {
                    await SendAsync(stream, s, 1, op, Packets.Fail(20), "cosmofiend-manager-invalid670");
                    return true;
                }
                await SendAsync(stream, s, 1, op, Packets.Ack(), "cosmofiend-manager-ack670");
                return true;
            }
            case 662:
            {
                if (s.Phase != "Dungeon")
                {
                    await SendAsync(stream, s, 1, op, Packets.Fail(20), "cosmofiend-behavior-outside662");
                    return true;
                }
                await SendAsync(stream, s, 1, op, Packets.Ack(), "cosmofiend-behavior-ack662");
                _log.Write($"DIAG cosmofiend-behavior id={s.Selected?.Id} dungeon={s.DungeonId} bytes={Convert.ToHexString(body)}");
                return true;
            }
            case 663:
            {
                if (s.Phase != "Dungeon" || body.Length < 12)
                {
                    await SendAsync(stream, s, 1, op, Packets.Fail(20), "cosmofiend-symbol-outside663");
                    return true;
                }
                s.CosmoFiend.Symbols[BitConverter.ToUInt32(body, 4)] = body[8];
                await SendAsync(stream, s, 1, op, Packets.Ack(), "cosmofiend-symbol-ack663");
                _log.Write($"DIAG cosmofiend-symbol id={s.Selected?.Id} key={BitConverter.ToUInt32(body, 4)} value={body[8]}");
                return true;
            }
            case 696:
            {
                if (s.Phase != "Dungeon")
                {
                    await SendAsync(stream, s, 1, op, Packets.Fail(20), "cosmofiend-monsterhp-outside696");
                    return true;
                }
                await SendAsync(stream, s, 1, op, Packets.Ack(), "cosmofiend-monsterhp-ack696");
                return true;
            }
            case 867:
                await SendAsync(stream, s, 1, op, Packets.Ack(), "cosmofiend-members-ack867");
                return true;
            case 1353:
                await SendAsync(stream, s, 1, op, Packets.Ack(), "cosmofiend-info-ack1353");
                return true;
        }
        return false;
    }

    private async Task<bool> StartCosmoFiendWarAsync(Stream stream, GameSession s, byte[] body, ushort ackOp=667)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town")
        {
            await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-phase667");
            return true;
        }
        if (s.CosmoFiend != null)
        {
            await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-active667");
            return true;
        }
        long ownTickets = CharStore.GetInventory(s.Selected)
            .Where(i => i.ItemId == CosmoFiendWarRun.EntryCostItem)
            .Sum(i => i.Count);
        if (ownTickets < CosmoFiendWarRun.EntryCostCount) return false;

        await _partyGate.WaitAsync();
        try
        {
            if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
            var party = SpecialMembers(s);
            bool leader = party.Length > 0 && party[0] == s;
            bool waiting = party.All(p => p.Phase == "Town");
            if (!leader || !waiting || party.Length < (s.SpecialPartyMode is 2 or 5 or 6 ? 1 : 2) || party.Length > CosmoFiendWarRun.MemberMax)
            {
                await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-members667");
                return true;
            }
            var now = DateTimeOffset.UtcNow;
            foreach (var p in party)
            {
                if (p.Selected == null || p.Selected.Level < CosmoFiendWarRun.MinLevel)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-level667");
                    return true;
                }
                var counts = CharStore.GetDungeonCounts(p.Selected, now);
                if (counts.CosmoFiendDaily >= CosmoFiendWarRun.DailyEntryCap || counts.CosmoFiendWeekly >= CosmoFiendWarRun.WeeklyClearCap)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-count667");
                    return true;
                }
                long tickets = CharStore.GetInventory(p.Selected)
                    .Where(x => x.ItemId == CosmoFiendWarRun.EntryCostItem)
                    .Sum(x => x.Count);
                if (tickets < CosmoFiendWarRun.EntryCostCount)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-cost667");
                    return true;
                }
            }
            var rows = new CharRow[party.Length];
            for (int i = 0; i < party.Length; i++)
            {
                var paid = _store.SpendPreyTicket(party[i].Selected, CosmoFiendWarRun.EntryCostItem, CosmoFiendWarRun.EntryCostCount);
                if (paid == null)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "cosmofiend-start-spend667");
                    return true;
                }
                var entered = _store.RecordCosmoFiendEntry(paid, now, out bool granted);
                if (entered == null || !granted)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "cosmofiend-start-entry667");
                    return true;
                }
                rows[i] = entered;
            }
            var run = new CosmoFiendWarRun((uint)s.Selected.Id, now);
            for (int i = 0; i < party.Length; i++)
            {
                party[i].CosmoFiend = run;
                party[i].CosmoFiendRewards = Array.Empty<(uint, uint)>();
                party[i].SpecialRunKind = CosmoFiendWarRun.Kind;
                party[i].SpecialRunPartyId = s.PartyId;
                party[i].SpecialRunMembers = party.Length;
                party[i].SpecialPartyMode = 0;
                ApplyTicketRow(party[i], rows[i]);
            }
            _log.Write($"DIAG cosmofiend-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} expires={run.ExpiresAt:o}");
            await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "cosmofiend-start-ack667");
            foreach (var p in party)
            {
                long left = CharStore.GetInventory(p.Selected)
                    .Where(i => i.ItemId == CosmoFiendWarRun.EntryCostItem)
                    .Sum(i => i.Count);
                await SendAsync(p.Stream, p, 0, 585, CosmoFiendWarRun.CostPacket((ushort)p.Selected.Id, true, left), "cosmofiend-start-cost599");
                await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "cosmofiend-start-prepare595");
                await SendAsync(p.Stream, p, 0, 583, run.TimerPacket(now), "cosmofiend-start-timer597");
                await SendDungeonCountsAsync(p.Stream, p);
            }
            return true;
        }
        finally
        {
            _partyGate.Release();
        }
    }

    private async Task MarkCosmoFiendClearAsync(GameSession s)
    {
        if (s.SpecialRunKind != CosmoFiendWarRun.Kind || s.CosmoFiend == null || !CosmoFiendWarRun.IsCosmoFiendDungeon(s.DungeonId)) return;
        var now = DateTimeOffset.UtcNow;
        var run = s.CosmoFiend;
        bool changed = run.MarkCleared(s.DungeonId, now);
        _log.Write($"DIAG cosmofiend-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} changed={changed} finished={run.Finished} cleared=[{string.Join(",", run.Cleared)}]");
        if (!changed) return;
        foreach (var member in SpecialMembers(s))
        {
            await SendAsync(member.Stream, member, 0, 583, run.TimerPacket(now), "cosmofiend-clear-timer597");
            if (run.Finished) await SendAsync(member.Stream, member, 0, 588, run.ResultPacket(true), "cosmofiend-clear-result602");
        }
    }

    private async Task<CharRow> GrantCosmoFiendLootAsync(Stream stream, GameSession s)
    {
        s.CosmoFiendRewards = Array.Empty<(uint, uint)>();
        if (!CosmoFiendWarRun.IsCosmoFiendDungeon(s.DungeonId)) return s.Selected;
        if (!CosmoFiendWarRun.IsBossDungeon(s.DungeonId))
        {
            s.CardEquipment = 0;
            s.FreeCardClaimed = true;
            _log.Write($"DIAG cosmofiend-settle-mid id={s.Selected?.Id} dungeon={s.DungeonId}");
            return s.Selected;
        }
        if (CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId))
        {
            uint particles = (uint)Random.Shared.Next(4, 7);
            s.CosmoFiendRewards = new (uint, uint)[] { (10306750u, particles), (10308807u, 50u) };
            s.CardEquipment = 0;
            s.FreeCardClaimed = false;
            _log.Write($"DIAG cosmofiend-normal-card id={s.Selected?.Id} dungeon={s.DungeonId} particles={particles} undying=50");
            return s.Selected;
        }
        var now = DateTimeOffset.UtcNow;
        var recorded = _store.RecordCosmoFiendClear(s.Selected, now, out bool granted);
        if (recorded == null) return null;
        if (!granted)
        {
            s.CardEquipment = 0;
            s.FreeCardClaimed = true;
            _log.Write($"DIAG cosmofiend-settle-cap id={s.Selected?.Id} dungeon={s.DungeonId}");
            return recorded;
        }
        ApplyTicketRow(s, recorded);
        bool isGuideOrSolo = CosmoFiendWarRun.IsGuideMap(s.DungeonId) || CosmoFiendWarRun.IsSoloMap(s.DungeonId);
        uint antimatter = isGuideOrSolo
            ? (Random.Shared.Next(100) < 10 ? 12u : (uint)Random.Shared.Next(6, 10))
            : (Random.Shared.Next(100) < 10 ? 20u : (uint)Random.Shared.Next(11, 14));
        uint undying = isGuideOrSolo ? 75u : 100u;
        s.CosmoFiendRewards = new (uint, uint)[] { (10308807u, undying), (10306750u, antimatter) };
        s.CardEquipment = 0;
        s.FreeCardClaimed = false;
        _log.Write($"DIAG cosmofiend-settle-card id={s.Selected?.Id} dungeon={s.DungeonId} guideOrSolo={isGuideOrSolo} particles={antimatter} undying={undying}");
        await SendDungeonCountsAsync(stream, s);
        return recorded;
    }

    // Noti 1434 (0x59A, DNF_unpacked.exe 0x02A4FEF0): 团本已用入场/通关次数表 (map @ raidMgr+0x380).
    // 客户端 0x02A5DD00(raidId, kind: 0=dailyUsed, 1=weeklyUsed, 2=extraWeeklyUsed) 未命中返回 -1，
    // 会导致界面显示 1-(-1)=2/1、2-(-1)=3/2、希洛克 2-(-1)-(-1)=4/2。
    // 线格式: U8 count + count * (U8 raidIndex, U32 dailyUsed, U32 weeklyUsed, U32 extraUsed, U8 subCount=0).
    // raid.lst 索引: 2=超时空漩涡, 3=普雷·伊希斯, 6=希洛克攻坚战, 7=混沌之奥兹玛.
    internal static byte[] BuildRaidClearCounts1434(CharStore.DungeonCounts counts)
    {
        var w = new System.Collections.Generic.List<byte>(1 + 4 * 14);
        w.Add(4);
        WriteRaid(2, counts.CosmoFiendDaily, counts.CosmoFiendWeekly, 0);
        WriteRaid(3, counts.PreyDaily, counts.PreyWeekly, 0);
        WriteRaid(6, counts.SiroccoRaidDaily, counts.SiroccoRaidWeekly, 0);
        WriteRaid(7, counts.OzmaDaily, counts.OzmaWeekly, 0);
        return w.ToArray();

        void WriteRaid(byte raidIndex, int dailyUsed, int weeklyUsed, int extraUsed)
        {
            w.Add(raidIndex);
            Wire.PutU32(w, (uint)Math.Max(0, dailyUsed));
            Wire.PutU32(w, (uint)Math.Max(0, weeklyUsed));
            Wire.PutU32(w, (uint)Math.Max(0, extraUsed));
            w.Add(0);
        }
    }

    // Noti 1434 (团本每日/每周已用次数) + Noti 1295 (门票限购表, DNF.exe 0x02A4F9C0 固定 4 组 key=1..4: key, bought, limit, flag)
    // + Noti 1448/1449 (不渝之咏账号/角色每周上限).
    private async Task SendRaidEntranceInfoAsync(Stream stream, GameSession s)
    {
        var counts = s.Selected != null
            ? CharStore.GetDungeonCounts(s.Selected, DateTimeOffset.UtcNow)
            : new CharStore.DungeonCounts(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        await SendAsync(stream, s, 0, 1434, BuildRaidClearCounts1434(counts), "raid-clear-counts1434");

        // DNF.exe 0x02A5A750/0x02A5A838 校验 bought < limit (keys 1..4 对应安徒恩/卢克/超时空/普雷门票商店限购).
        byte[] ticketLimit1295 = new byte[]
        {
            1, 0, 10, 0,
            2, 0, 10, 0,
            3, 0, 10, 0,
            4, 0, 10, 0,
        };
        await SendAsync(stream, s, 0, 1295, ticketLimit1295, "raid-ticket-limit1295");

        var acctLimit = new System.Collections.Generic.List<byte>();
        Wire.PutU16(acctLimit, 1);
        Wire.PutU32(acctLimit, 10308807u);
        Wire.PutU32(acctLimit, 0u);
        Wire.PutU32(acctLimit, 4000u);
        await SendAsync(stream, s, 0, 1448, acctLimit.ToArray(), "raid-account-limit1448");

        var charLimit = new System.Collections.Generic.List<byte>();
        Wire.PutU16(charLimit, 1);
        Wire.PutU32(charLimit, 10308807u);
        Wire.PutU32(charLimit, 0u);
        Wire.PutU32(charLimit, 650u);
        await SendAsync(stream, s, 0, 1449, charLimit.ToArray(), "raid-char-limit1449");
    }
}
