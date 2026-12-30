using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameSession
{
    internal Dictionary<int,int>? FiendWarSymbols;
    internal byte FiendWarPhase;
    internal Dictionary<int,byte> FiendWarAreas=new();
}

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
                await SendRaidClockAsync(s,now);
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
        // 普通模式 微型粒子加速器 (10306760)，引导/单人模式 微型粒子加速器β (10309054)。
        long ticketItem = RaidEntryTicket(s);
        long ownTickets = CharStore.GetInventory(s.Selected)
            .Where(i => i.ItemId == ticketItem)
            .Sum(i => i.Count);
        if (ownTickets < CosmoFiendWarRun.EntryCostCount) return false;

        await _partyGate.WaitAsync();
        try
        {
            if (s.PartyId == 0) s.PartyId = _parties.Join(0, s.Account, (uint)s.Selected.Id).PartyId;
            var party = RaidStartMembers(s);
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
                if (!_store.UnlimitedEntries && (counts.CosmoFiendDaily >= CosmoFiendWarRun.DailyEntryCap || counts.CosmoFiendWeekly >= CosmoFiendWarRun.WeeklyClearCap))
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-count667");
                    return true;
                }
                long tickets = CharStore.GetInventory(p.Selected)
                    .Where(x => x.ItemId == ticketItem)
                    .Sum(x => x.Count);
                if (tickets < CosmoFiendWarRun.EntryCostCount)
                {
                    await SendAsync(stream, s, 1, ackOp, Packets.Fail(20), "cosmofiend-start-cost667");
                    return true;
                }
            }
            var rows = _store.StartRaidParty(party.Select(p => p.Selected).ToArray(), 12, now, party.Select(_ => ticketItem).ToArray());
            if (rows == null) {
                await SendAsync(stream, s, 1, ackOp, Packets.Fail(22), "cosmofiend-start-entry667");
                return true;
            }
            var run = new CosmoFiendWarRun((uint)s.Selected.Id, now);
            run.Link.Start(party, _parties);
            if(run.Link.Team){
                run.Field=new FiendWarField(run);
                if(s.Anton is {RaidType:2} roster)roster.FiendWarClears=run.ClearCounts;
            }
            for (int i = 0; i < party.Length; i++)
            {
                party[i].CosmoFiend = run;
                party[i].CosmoFiendRewards = Array.Empty<(uint, uint)>();
                party[i].SpecialRunKind = CosmoFiendWarRun.Kind;
                party[i].SpecialRunPartyId = party[i].PartyId;
                party[i].SpecialRunMembers = _parties.Members(party[i].PartyId).Count;
                party[i].SpecialPartyMode = 0;
                ApplyTicketRow(party[i], rows[i]);
            }
            _log.Write($"DIAG cosmofiend-start-accepted party={s.PartyId} raid={run.Id} members={party.Length} expires={run.ExpiresAt:o}");
            await SendAsync(stream, s, 1, ackOp, Packets.Ack(), "cosmofiend-start-ack667");
            foreach (var p in party)
            {
                long left = CharStore.GetInventory(p.Selected)
                    .Where(i => i.ItemId == ticketItem)
                    .Sum(i => i.Count);
                await SendAsync(p.Stream, p, 0, 585, CosmoFiendWarRun.CostPacket((ushort)p.Selected.Id, true, left), "cosmofiend-start-cost599");
                await SendAsync(p.Stream, p, 0, 581, Array.Empty<byte>(), "cosmofiend-start-prepare595");
                if(run.Field!=null){
                var point=CosmoFiendWarRun.Sectors[2];
                p.ChannelEntryAreaPending=false;
                p.Town=57; p.Area=2; p.X=point.X; p.Y=point.Y; p.Dir=5;
                await SendTownAreaAsync(p.Stream,p);
            }
            if(ackOp!=658)await SendRaidClockAsync(p,now); // C658 refreshes after N578.
                await SendDungeonCountsAsync(p.Stream, p);
            }
            return true;
        }
        finally
        {
            _partyGate.Release();
        }
    }

    // N1513 uses the area index in fiendwar.etc, not the dungeon ID used by N571.
    // Remove departed members before adding their new location. The client
    // stores one member map per area; updating one does not clear the others.
    private async Task SendFiendWarAreasAsync(GameSession viewer,
        IReadOnlyDictionary<int,uint> visits,GameSession[] live,bool replay)
    {
        var previous=viewer.FiendWarAreas;
        var current=live.ToDictionary(p=>p.Selected.Id,p=>
            visits.TryGetValue(p.Selected.Id,out var dungeon) ? CosmoFiendWarRun.RaidArea(dungeon) :
            p.Town==57 && p.Area is >=2 and <=31 ? (byte)p.Area : (byte)2);
        var rows=new List<byte>{0};
        void Add(uint action,int id,byte area){
            Wire.PutU32(rows,action);
            rows.Add(area);
            Wire.PutU32(rows,(uint)id);
            Wire.PutU32(rows,0);
            rows[0]++;
        }
        foreach(var pair in previous)
            if(!current.TryGetValue(pair.Key,out byte area) || pair.Value!=area)Add(2,pair.Key,pair.Value);
        foreach(var pair in current.OrderBy(kv=>kv.Key))
            if(replay || previous.GetValueOrDefault(pair.Key)!=pair.Value)Add(1,pair.Key,pair.Value);
        if(rows[0]==0)return;
        await SendToSessionAsync(viewer,0,1513,rows.ToArray(),
            $"fiendwar-areas1513 viewer={viewer.Selected.Id} members={string.Join(",",current.Select(p=>$"{p.Key}@{p.Value}"))}");
        viewer.FiendWarAreas=current;
    }

    private async Task HandleFiendWarWorldReportAsync(GameSession s,byte[] body)
    {
        var war=s.CosmoFiend;
        if(body.Length!=8 || war==null || !CurrentPlayer(s) || !IsWorldBoss(s) ||
           s.SpecialPeerReadyMap!=s.MapId || s.SettlementStarted || !war.PatternsStarted ||
           !LiveRun(war,DateTimeOffset.UtcNow) || !WorldsReady(s))return;
        var party=_parties.Members(s.PartyId);
        int host=HostSlotFor(s,party);
        if(host>=party.Count || party[host].Item2!=(uint)s.Selected.Id)return;
        int side=CosmoFiendWarRun.WorldSide(s.DungeonId);
        int kind=BitConverter.ToInt32(body,0),value=BitConverter.ToInt32(body,4);
        lock(war){
            if(!war.ApplyWorldReport(side,kind,value))return;
            _log.Write($"DIAG fiendwar-report1546 char={s.Selected.Id} side={side} kind={kind} value={value} planets={war.Planets} hp={war.WorldHp[0]}/{war.WorldHp[1]} view={war.WorldViewHp[0]}/{war.WorldViewHp[1]}");
        }
        await BroadcastRaidMarksAsync(s);
    }

    private async Task SendFiendWarProgressAsync(GameSession viewer,CosmoFiendWarRun war,
        IReadOnlyDictionary<int,uint> visits,bool replay,bool syncPositions=true)
    {
        var live=LinkedPlayers(viewer);
        bool active=!war.Finished && !war.Failed;
        if(syncPositions && active && war.Field!=null && CosmoFiendWarRun.Worlds.All(visits.Values.Contains))
            war.Field.SetWorlds(true);
        if(active && viewer.FiendWarPhase!=2){
            // The Fiend War controller has a separate lifecycle from N574.
            await SendToSessionAsync(viewer,0,1511,[1,0,0],"fiendwar-prepare1511");
            await SendToSessionAsync(viewer,0,1511,[2,0,0],"fiendwar-start1511");
            viewer.FiendWarPhase=2;
            replay=true;
        }
        if(active && syncPositions)await SendFiendWarAreasAsync(viewer,visits,live,replay);
        if(war.Field is {} field && (active || field.LostAt!=0))
            await SendFiendFieldAsync(viewer,war,field,replay);
        var state=new AntonRaid();
        for(int i=0;i<CosmoFiendWarRun.Bases.Length;i++)
            state.Symbols[86+i]=war.Cleared.Contains(CosmoFiendWarRun.Bases[i])?0:1;
        void World(int side,uint dungeon){
            bool done=war.Cleared.Contains(dungeon);
            bool inside=visits.Values.Contains(dungeon);
            bool atBoss=inside && live.Any(m=>m.DungeonId==dungeon && IsWorldBoss(m) && m.SpecialPeerReadyMap==m.MapId);
            state.Symbols[92+side]=done?10:atBoss?war.WorldAction[side]:inside?2:war.BasesOpen?1:0;
            state.Symbols[95+side]=done?0:war.WorldHp[side];
            state.Symbols[110+side]=done?0:war.WorldViewHp[side];
        }
        lock(war){
            World(0,291100364);
            World(1,291100339);
            state.Symbols[94]=war.Planets;
        }
        state.Symbols[105]=1;
        var delta=new AntonRaid();
        bool roundChanged=viewer.FiendWarSymbols?.GetValueOrDefault(94)!=state.Symbols[94] &&
                          state.Symbols[94] is 0 or 1111;
        foreach(var (key,value) in state.Symbols){
            // Avoid redisplaying command-center announcements on HP ticks.
            if(viewer.FiendWarSymbols==null || viewer.FiendWarSymbols.GetValueOrDefault(key)!=value ||
               (roundChanged && key is 95 or 96) ||
               (replay && key is 92 or 93 or 94 or 95 or 96 or 110 or 111))
                delta.Symbols[key]=value;
        }
        if(delta.Symbols.Count>0){
            // V34 consumes 92..96 in the encounter and 110/111 in its own HP panel.
            await SendToSessionAsync(viewer,0,1518,AntonPackets.Symbols(delta),
                $"fiendwar-symbols1518 char={viewer.Selected.Id} top={state.Symbols[92]}/{state.Symbols[95]} bottom={state.Symbols[93]}/{state.Symbols[96]} planets={state.Symbols[94]} view={state.Symbols[110]}/{state.Symbols[111]}");
            viewer.FiendWarSymbols=state.Symbols;
        }
        if(!active && viewer.FiendWarPhase==2){
            // V34: 3 replays the opening, 4 opens an empty result before
            // the elapsed time is available. Success is presented once by
            // N574/N588 at phase clear. Only failure needs a terminal N1511.
            if(!war.Finished)
                await SendToSessionAsync(viewer,0,1511,[5,0,0],"fiendwar-end1511 phase=5");
            viewer.FiendWarPhase=war.Finished?(byte)4:(byte)5;
            viewer.FiendWarAreas.Clear();
        }
    }


    // Use the native C46 completion reports. Battlefields have their own
    // navigable maps in town 57. A normal sector clear resumes that map.
    private async Task FinishFiendWarRoomAsync(GameSession p, CosmoFiendWarRun war)
    {
        p.FreeCardClaimed=true;
        if(CosmoFiendWarRun.Worlds.Contains(p.DungeonId)){
            if(war.Finished)await BeginDeferredRaidDrawAsync(p,DateTimeOffset.UtcNow);
            return;
        }
        if(war.Finished || war.Failed || _specialDispatch.Value!=null)return;
        var party=SpecialMembers(p);
        if(party.Length==0 || party.Length!=p.SpecialRunMembers ||
            party.Any(m=>m.CosmoFiend!=war || m.Phase!="Dungeon" || m.DungeonId!=p.DungeonId ||
                         !m.SettlementStarted || !m.SettlementPublished))return;
        var leader=party[0];
        _log.Write($"DIAG fiendwar-sector-ready party={p.PartyId} area={CosmoFiendWarRun.RaidArea(p.DungeonId)}");
        await RetreatSpecialPartyAsync(leader.Stream,leader,"fiendwar-sector",[],clearedReturn:true);
    }
    private async Task MarkCosmoFiendClearAsync(GameSession s)
    {
        if (s.SpecialRunKind != CosmoFiendWarRun.Kind || s.CosmoFiend == null || !CosmoFiendWarRun.IsCosmoFiendDungeon(s.DungeonId)) return;
        var now = DateTimeOffset.UtcNow;
        var run = s.CosmoFiend;
        int elapsed = (int)Math.Max(0, (now - run.StartedAt).TotalSeconds);
        bool wasFinished = run.Finished;
        bool changed = run.MarkCleared(s.DungeonId, now);
        _log.Write($"DIAG cosmofiend-clear id={s.Selected?.Id} raid={run.Id} dungeon={s.DungeonId} changed={changed} finished={run.Finished} elapsed={elapsed} cleared=[{string.Join(",", run.Cleared)}]");
        if (!changed) return;
        if(run.Field!=null){
            var members=LinkedPlayers(s);
            foreach(var member in members.Where(p=>p.PartyId==s.PartyId && p.DungeonId==s.DungeonId &&
                        run.Link.Seats.GetValueOrDefault(p.Selected.Id)==s.PartyId)){
                int id=member.Selected.Id;
                run.ClearCounts[id]=(byte)Math.Min(byte.MaxValue,run.ClearCounts.GetValueOrDefault(id)+1);
            }
            // Do not replay the phase clock or mix per-sector wins with weekly clears.
            if(s.Anton is {RaidType:2} raid){
                var roster=DisplayRoster(s);
                foreach(var viewer in members.Where(p=>p.Anton==raid)){
                    try{await BindRaidRosterAsync(viewer,roster);}
                    catch(Exception e) when(e is IOException or ObjectDisposedException or System.Net.Sockets.SocketException){
                        _log.Write($"DIAG fiendwar-roster disconnected char={viewer.Selected.Id}");
                    }
                }
            }
        }
        if(CosmoFiendWarRun.Worlds.Contains(s.DungeonId))run.Link.Contributors.Add(s.PartyId);
        if (!wasFinished && run.Finished) await SettleRaidStageAsync(s, 1, true, elapsed);
        await RefreshRaidClocksAsync(s,now);
    }

    private Task<CharRow> GrantCosmoFiendLootAsync(Stream stream, GameSession s)
    {
        s.CosmoFiendRewards = Array.Empty<(uint, uint)>();
        if (!CosmoFiendWarRun.IsCosmoFiendDungeon(s.DungeonId)) return Task.FromResult(s.Selected);
        if (CosmoFiendWarRun.IsNormalSpaceMap(s.DungeonId) && s.CosmoFiend == null)
        {
            uint particles = (uint)Random.Shared.Next(4, 7);
            s.CosmoFiendRewards = new (uint, uint)[] { (10306750u, particles), (10308807u, 50u) };
            s.CardEquipment = 0;
            s.FreeCardClaimed = false;
            _log.Write($"DIAG cosmofiend-normal-card id={s.Selected?.Id} dungeon={s.DungeonId} particles={particles} undying=50");
            return Task.FromResult(s.Selected);
        }
        s.CardEquipment = 0;
        s.FreeCardClaimed = true;
        _log.Write($"DIAG cosmofiend-settle-raid-stage id={s.Selected?.Id} dungeon={s.DungeonId} draw={s.RaidDraw!=null}");
        return Task.FromResult(s.Selected);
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
            ? _store.DisplayDungeonCounts(s.Selected, DateTimeOffset.UtcNow)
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
