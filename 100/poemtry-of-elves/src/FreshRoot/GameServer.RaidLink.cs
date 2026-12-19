using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// Run-scoped. Never add virtual characters to the roster, rewards or personal counters.
internal sealed class RaidLink
{
    internal readonly Guid Instance=Guid.NewGuid();
    internal bool Enabled;
    internal AntonPackets.Seat[] DisplayOnly=[];
    internal readonly Dictionary<int,uint> Seats=new();
    internal readonly HashSet<uint> Assisted=new();
    internal readonly HashSet<uint> Contributors=new();
    internal bool Team=>Seats.Count>1;
    internal int Squads=>Seats.Values.Distinct().Count();
    internal void Start(GameSession[] party){
        foreach(var p in party)Seats.Add(p.Selected.Id,p.PartyId);
    }
    internal bool Complete(GameSession[] live)=>live.Length==Seats.Count &&
        live.All(p=>p.PartyId!=0 && Seats.TryGetValue(p.Selected.Id,out uint id) && id==p.PartyId);
}

public sealed partial class GameServer
{
    // N1786: raid type, notice subtype 1, then the three C1634 integers.
    private async Task HandleRaidMarkerAsync(GameSession s,byte[] body){
        await _partyGate.WaitAsync();
        try{
            var raid=s.Anton;
            var run=ModernRun(s);
            int action=body.Length==12?BitConverter.ToInt32(body,0):-1;
            int slot=body.Length==12?BitConverter.ToInt32(body,4):-1;
            int target=body.Length==12?BitConverter.ToInt32(body,8):-1;
            if(!CurrentPlayer(s) || raid==null || raid.CharacterId!=s.Selected.Id ||
               !((run is SiroccoRun && raid.RaidType==6)||(run is OzmaRun && raid.RaidType==7)) ||
               !LiveRun(run,DateTimeOffset.UtcNow) || action is <0 or >1 || slot is <0 or >7 ||
               (action==0 && target is <0 or >255)){
                await SendToSessionAsync(s,1,1634,Packets.Fail(20),$"raid-marker-invalid action={action} slot={slot} target={target}");
                return;
            }
            byte[] notice=[raid.RaidType,1,0,0,0,..body];
            await SendToSessionAsync(s,1,1634,Packets.Ack(),"raid-marker-ack1634");
            foreach(var peer in LinkedPlayers(s).Where(p=>p.Anton==raid))
                await SendToSessionAsync(peer,0,1786,notice,$"raid-marker1786 char={peer.Selected.Id} action={action} slot={slot} target={target}");
        }finally{_partyGate.Release();}
    }

    // N578 kind 3 binds the local raid ID before the client handles N574.
    private async Task BindRaidRosterAsync(GameSession peer,AntonPackets.Seat[] roster){
        if(peer.Anton?.RaidType is not (6 or 7))return;
        await SendToSessionAsync(peer,0,578,AntonPackets.Modify(peer.Anton,peer.Selected,3,roster),
            $"raid-bind578 char={peer.Selected.Id} raid={peer.Anton.Id} seats={roster.Length}");
    }
    private static RaidLink LinkFor(object run)=>run switch{
        SiroccoRun a=>a.Link, OzmaRun b=>b.Link, PreyRun c=>c.Link, CosmoFiendWarRun d=>d.Link, _=>null
    };
    private GameSession[] LinkedPlayers(GameSession s){
        var run=ModernRun(s);
        return run==null ? [] : _online.Values.Where(p=>p.GamePort==s.GamePort &&
            ReferenceEquals(ModernRun(p),run) && CurrentPlayer(p) && p.Stream!=null &&
            p.SpecialRunPartyId==p.PartyId && p.PartyId!=0).ToArray();
    }
    private static bool Visiting(GameSession p)=>p.Phase is "Dungeon" or "DungeonSelect";
    private static bool GateRoom(GameSession p)=>p.Phase=="Dungeon" && !p.SettlementStarted &&
        SiroccoRun.IsGate(p.DungeonId) && SiroccoDungeons.Find(p.DungeonId)?.Boss==p.MapId;
    private static bool LiveRun(object run,DateTimeOffset now)=>run switch{
        SiroccoRun a=>a.Remaining(now)>0, OzmaRun b=>b.Remaining(now)>0,
        PreyRun c=>c.Remaining(now)>0, CosmoFiendWarRun d=>d.Remaining(now)>0, _=>false
    };
    private static int SquadLimit(object run)=>run is SiroccoRun?4:run is CosmoFiendWarRun?2:3;

    // Only N578, C1353 and the readiness display use these rows. Neither the party
    // service nor the dungeon, reward and persistence code sees synthetic IDs.
    private AntonPackets.Seat[] DisplayRoster(GameSession s){
        var real=RaidRoster(s);
        // The navigation panel represents real players. Test assistants only drive objectives.
        if(s.Anton?.RaidType==6)return real.OrderBy(x=>x.Squad).ThenBy(x=>x.Position).ToArray();
        var link=LinkFor(ModernRun(s));
        return link is {Enabled:true} ? [..real,..link.DisplayOnly] : real;
    }
    private AntonPackets.Seat[] MakeDisplaySeats(GameSession s,object run){
        var real=RaidRoster(s);
        int limit=SquadLimit(run);
        if(real.Length!=LinkFor(run).Seats.Count || real.Any(p=>p.Squad<1 || p.Position>=4) ||
           real.Select(p=>(p.Squad,p.Position)).Distinct().Count()!=real.Length)
            throw new InvalidDataException("请先确认真人分队。");
        var squads=real.Select(p=>p.Squad).Distinct().ToList();
        if(squads.Count>limit)throw new InvalidDataException("真人分队数量超过上限。");
        for(byte number=1;squads.Count<limit;number++)
            if(!squads.Contains(number))squads.Add(number);
        var extra=new List<AntonPackets.Seat>();
        int id=32000;
        foreach(byte squad in squads.Order())
            for(byte pos=0;pos<4;pos++){
                if(real.Any(p=>p.Squad==squad && p.Position==pos))continue;
                while(id>0 && (_online.ContainsKey(id) || _store.FindCharacter(id)!=null))id--;
                if(id==0)throw new InvalidDataException("没有可用的模拟编号。");
                var row=new CharRow(id--,"",0,$"模拟{squad}队{pos+1}",100,0,"{\"grow_type\":1}");
                extra.Add(new(row,squad,pos));
            }
        return extra.ToArray();
    }
    private async Task SendDisplayRosterAsync(GameSession s,GameSession[] players){
        var roster=DisplayRoster(s);
        var msg=AntonPackets.Modify(s.Anton,s.Selected,3,roster);
        var costs=ModernRaidEntryCosts(s);
        foreach(var peer in players){
            await SendToSessionAsync(peer,0,578,msg,$"raid-display578 char={peer.Selected.Id} seats={roster.Length}");
            await SendToSessionAsync(peer,0,585,costs,"raid-display585");
        }
    }
    private static string LinkStatus(object run,GameSession[] players){
        var link=LinkFor(run);
        var count=link.Squads;
        var prefix=$"真人 {count} 队，补位 {(link.Enabled?Math.Max(0,SquadLimit(run)-count):0)} 队";
        if(!link.Complete(players))return prefix+" · 原队员未到齐";
        if(count>=SquadLimit(run))prefix+="（各队均有真人）";
        switch(run){
            case SiroccoRun r:
                if(r.GatesOpen){
                    if(r.Phase!=1 || r.InBreak)return prefix+(r.InBreak?" · 团长找阿甘左开启二阶段":$" · 二阶段 第{r.Floor-3}层");
                    uint gate=r.FirstGate%1000;
                    return prefix+" · 四门已开 · "+(r.Floor switch{
                        1=>$"先进入 {gate+7} 开放其余三图，通关该图推进",
                        2=>$"通关 {gate+8} 和 {gate+9} 推进",
                        _=>$"前往 {gate+14}、{gate+15}"
                    });
                }
                var first=r.FirstGate==0?SiroccoRun.NormalGate:r.FirstGate;
                var sequence=Enumerable.Range(0,4).OrderBy(i=>r.GateRank(first+(uint)i));
                string order=string.Join(" → ",sequence.Select(i=>$"{i+1}号"));
                string hint=!link.Enabled && count<4?"请勾选模拟队伍补位":
                    !DoorsReady(r,players)?"请进入首领房，其他队可留在城镇":
                    players.FirstOrDefault(p=>GateRoom(p) && p.DungeonId==r.NextGate) is {} actor
                        ? $"选 {actor.Selected.Name} 点一键清房" : $"点击击杀 {r.NextGate-first+1} 号";
                return $"紫球从少到多  {order}   已过 {r.GateProgress}/4\n{hint}  ·  重置 {r.ResetCount} 次";
            case OzmaRun z:
                return prefix+(z.InBreak?" · 等待二阶段":z.Phase==1?$" · 主线 {OzmaRun.Phase1Main.Count(z.Cleared.Contains)}/3":" · 王座 610 → 611 → 608 → 612");
            case PreyRun p:
                return prefix+(p.Phase==1?$" · 圣地 {Math.Max(PreyRun.NormalSanctuaries.Count(p.Cleared.Contains),PreyRun.Sanctuaries.Count(p.Cleared.Contains))}/4 · 每人先打两图":" · 天空巢穴"+(p.NestEntered?"已进入":"待进入"));
            case CosmoFiendWarRun c:
                return prefix+$" · 兵营 {CosmoFiendWarRun.Bases.Count(c.Cleared.Contains)}/3 · 罗什 {CosmoFiendWarRun.Worlds.Count(c.Cleared.Contains)}/2";
            default:return "";
        }
    }
    public async Task<object> TestRaidLinkAsync(int charId,bool? enable=null,string instance=null,bool sync=false,int? door=null){
        await _testCommandGate.WaitAsync();
        _testCommandContext.Value=true;
        try{
            if(!_online.TryGetValue(charId,out var s) || !CurrentPlayer(s) || s.Selected.Id!=charId)
                throw new InvalidDataException("角色已离线。");
            var run=ModernRun(s);
            var link=LinkFor(run);
            if(link==null || !LiveRun(run,DateTimeOffset.UtcNow)){
                if(enable.HasValue || sync || door.HasValue)throw new InvalidDataException("请先开始攻坚。");
                return new {charId,available=false,enabled=false,instance="",status="开始攻坚后可开启本团补位。"};
            }
            var players=LinkedPlayers(s);
            var key=link.Instance.ToString("N");
            bool canFill=s.Anton!=null && link.Team && link.Complete(players) &&
                link.Squads<=SquadLimit(run) && link.Seats.Count<SquadLimit(run)*4;
            if(door is int number){
                if(key!=instance || number is <1 or >4 || run is not SiroccoRun gates ||
                    !link.Enabled || !DoorsReady(gates,players))
                    throw new InvalidDataException("请刷新本团状态，开启补位并等入场队伍加载首领房。");
                uint id=gates.FirstGate+(uint)(number-1);
                if(players.Any(p=>GateRoom(p) && p.DungeonId==id))
                    throw new InvalidDataException("真人所在门请用一键清当前房间。");
                if(id!=gates.NextGate)throw new InvalidDataException("顺序已变化，请按提示操作。");
                await SubmitDoorAsync(s,id);
            }
            if(sync){
                if(instance!=key || s.Anton==null || !link.Complete(players) ||
                    !_online.TryGetValue(s.Anton.CharacterId,out var leader) || leader.Anton!=s.Anton)
                    throw new InvalidDataException("攻坚队已变化，请刷新。");
                var roster=DisplayRoster(s);
                var snapshot=AntonPackets.Modify(s.Anton,leader.Selected,0,roster);
                foreach(var peer in players){
                    await SendToSessionAsync(peer,0,578,snapshot,"raid-resync578");
                    await BindRaidRosterAsync(peer,roster);
                    await SendRaidSelectionAsync(peer);
                    await SendToSessionAsync(peer,0,585,ModernRaidEntryCosts(peer),"raid-resync585");
                    await SendRaidClockAsync(peer,DateTimeOffset.UtcNow);
                }
            }
            if(enable.HasValue){
                if(instance!=key)throw new InvalidDataException("攻坚队已变化，请刷新后重试。");
                if(enable.Value && !canFill)
                    throw new InvalidDataException("需多人攻坚、原队员在线且有空位。");
                if(link.Enabled!=enable.Value){
                    link.DisplayOnly=enable.Value ? MakeDisplaySeats(s,run) : [];
                    link.Enabled=enable.Value;
                    if(run is SiroccoRun r && !r.GatesOpen){
                        if(r.GateProgress!=0)await ResetDoorSignalAsync(r,players);
                    }
                    _log.Write($"TEST raid-link char={charId} kind={s.SpecialRunKind} squads={link.Squads} enabled={link.Enabled}");
                    await SendDisplayRosterAsync(s,players);
                }
            }
            return new {charId,available=link.Enabled || canFill,enabled=link.Enabled,
                simulated=link.DisplayOnly.Length,real=link.Seats.Count,capacity=SquadLimit(run)*4,
                formation=string.Join("　",link.DisplayOnly.GroupBy(p=>p.Squad).Select(g=>$"{g.Key}队 +{g.Count()}")),
                doors=run is SiroccoRun sr && sr.Phase==1 && !sr.InBreak ? TestDoors(sr,players,s) : null,
                instance=key,status=LinkStatus(run,players),assisted=link.Assisted.Order().ToArray()};
        }finally{_testCommandContext.Value=false;_testCommandGate.Release();}
    }

    // Only fill unoccupied routes after the real squads have earned their objectives.
    private void ApplyRaidSupport(GameSession s,DateTimeOffset now){
        var run=ModernRun(s);
        var link=LinkFor(run);
        if(link==null || !link.Enabled || !LiveRun(run,now))return;
        var players=LinkedPlayers(s);
        if(!link.Complete(players))return;
        int teams=link.Squads;
        bool Available(uint id)=>!players.Any(p=>Visiting(p) && p.DungeonId==id);
        void Record(uint id){
            link.Assisted.Add(id);
            _log.Write($"TEST raid-support kind={s.SpecialRunKind} dungeon={id} real={teams}");
        }
        switch(run){
            case PreyRun p when p.Phase==1:
                var sites=PreyRun.IsPhase1(s.DungeonId) && s.DungeonId<10000?PreyRun.Sanctuaries:PreyRun.NormalSanctuaries;
                if(sites.Contains(s.DungeonId))link.Contributors.Add(s.PartyId);
                if(link.Contributors.Count<teams || sites.Count(p.Cleared.Contains)<teams+1 ||
                   players.Any(m=>p.ClearedP1ByChar.GetValueOrDefault((uint)m.Selected.Id)<2))return;
                foreach(uint id in sites)
                    if(Available(id) && p.CanEnter(id,now) && p.MarkCleared(id,0,now))Record(id);
                break;
            case OzmaRun z when !z.InBreak && z.Phase==1:
                if(OzmaRun.Phase1Main.Contains(s.DungeonId))link.Contributors.Add(s.PartyId);
                if(link.Contributors.Count<teams)return;
                uint[][] routes=[[100000594,100000596],[100000592,100000599,100000601],[100000604,100000603]];
                foreach(var path in routes){
                    if(z.Cleared.Contains(path[^1]) || !path.All(Available))continue;
                    foreach(uint id in path)
                        if(z.CanEnter(id,now) && z.MarkCleared(id,now))Record(id);
                }
                break;
            case OzmaRun z when z.Phase==2 && s.DungeonId==100000611:
                if(Available(100000608) && z.CanEnter(100000608,now) && z.MarkCleared(100000608,now))Record(100000608);
                break;
            case CosmoFiendWarRun c when teams==1:
                if(CosmoFiendWarRun.Bases.Contains(s.DungeonId) && CosmoFiendWarRun.Bases.Count(c.Cleared.Contains)==2)
                    foreach(uint id in CosmoFiendWarRun.Bases)
                        if(Available(id) && c.CanEnter(id,now) && c.MarkCleared(id,now))Record(id);
                if(CosmoFiendWarRun.Worlds.Contains(s.DungeonId))
                    foreach(uint id in CosmoFiendWarRun.Worlds)
                        if(Available(id) && c.CanEnter(id,now) && c.MarkCleared(id,now))Record(id);
                break;
        }
    }

    private static object TestDoors(SiroccoRun r,GameSession[] peers,GameSession selected){
        uint first=r.FirstGate==0?SiroccoRun.NormalGate:r.FirstGate;
        bool ready=r.Link.Enabled && DoorsReady(r,peers);
        return Enumerable.Range(0,4).Select(i=>{
            uint id=first+(uint)i;
            int balls=r.GateRank(id);
            bool occupied=peers.Any(p=>Visiting(p) && p.DungeonId==id);
            return new {number=i+1,balls,done=balls<=r.GateProgress,occupied,
                mine=Visiting(selected) && selected.DungeonId==id,
                next=balls==r.GateProgress+1,canKill=ready && !occupied && id==r.NextGate};
        }).ToArray();
    }
    private static bool DoorsReady(SiroccoRun r,GameSession[] peers){
        if(r.GatesOpen || r.FirstGate==0 || r.Phase!=1 || r.InBreak || !r.Link.Complete(peers))return false;
        var groups=peers.GroupBy(p=>p.PartyId).ToArray();
        if(groups.Length is <1 or >4 || (!r.Link.Enabled && groups.Length!=4))return false;
        var occupied=new HashSet<uint>();
        foreach(var group in groups){
            if(r.Link.Enabled && group.All(p=>p.Phase=="Town"))continue;
            uint id=group.First().DungeonId;
            if(!occupied.Add(id) || !r.CorrectSet(id) ||
                group.Any(p=>!GateRoom(p) || p.DungeonId!=id ||
                    (r.Link.Enabled && (p.SpecialPeerReadyMap!=p.MapId || p.PlayerDead))))return false;
        }
        return occupied.Count>0;
    }
    private static byte[] DoorSymbols(SiroccoRun r,bool reset=false){
        var packet=new AntonRaid();
        packet.Symbols[201]=r.Floor;
        packet.Symbols[202]=reset?1:0;
        for(uint i=0;i<4;i++){
            packet.Symbols[203+(int)i]=r.Symbols[203+i];
            packet.Symbols[232+(int)i]=r.Symbols[232+i];
        }
        return AntonPackets.Symbols(packet);
    }
    private async Task BroadcastDoorsAsync(SiroccoRun r,GameSession[] peers,bool reset=false){
        var packet=DoorSymbols(r,reset);
        foreach(var p in peers)
            await SendToSessionAsync(p,0,570,packet,"sirocco-link570");
    }
    private async Task ResetDoorSignalAsync(SiroccoRun r,GameSession[] peers,bool alreadyReset=false){
        if(!alreadyReset)r.ResetGates();
        r.Link.Assisted.Clear();
        await BroadcastDoorsAsync(r,peers,true);
        await BroadcastDoorsAsync(r,peers);
        _log.Write($"DIAG sirocco-door-reset raid={r.Id} resets={r.ResetCount}");
    }
    private async Task SubmitDoorAsync(GameSession s,uint? manualGate=null){
        var r=s.Sirocco;
        var peers=LinkedPlayers(s);
        var now=DateTimeOffset.UtcNow;
        if(!LiveRun(r,now) || r.GatesOpen)return;
        if(!DoorsReady(r,peers)){
            await ResetDoorSignalAsync(r,peers);
            return;
        }
        uint gate=manualGate??s.DungeonId;
        if(r.GateRank(gate)<=r.GateProgress)return; // duplicate report from a teammate
        if(!r.Signal(gate,now)){
            await ResetDoorSignalAsync(r,peers,true);
            return;
        }
        if(manualGate.HasValue)r.Link.Assisted.Add(gate);
        _log.Write($"DIAG sirocco-door raid={r.Id} gate={gate} manual={manualGate.HasValue} progress={r.GateProgress}");
        await BroadcastDoorsAsync(r,peers);
        if(!r.GatesOpen)return;
        // The script destroys all keepers together. Resolve each real party once;
        // later C39s hit the ordinary per-room duplicate filter.
        foreach(var squad in peers.GroupBy(p=>p.PartyId)){
            var lead=SpecialMembers(squad.First()).FirstOrDefault();
            if(lead==null || !GateRoom(lead))continue;
            foreach(var member in squad.Where(GateRoom))r.Credit(member.Selected.Id,member.DungeonId);
            var actor=Packets.BaseRoomMonsters(lead.MapId).Single(m=>m.Item4==3);
            await DispatchCoreAsync(lead.Stream,lead,"raid-doors",39,
                [..BitConverter.GetBytes((uint)actor.Item1),..BitConverter.GetBytes((ushort)lead.Selected.Id)]);
        }
        await RefreshRaidClocksAsync(s,now);
    }

    private static bool IsWorldBoss(GameSession p)=>p.CosmoFiend!=null &&
        p.Phase=="Dungeon" && CosmoFiendWarRun.Worlds.Contains(p.DungeonId) &&
        SpecialDungeons.Find(p.DungeonId)?.Boss==p.MapId;
    private bool WorldsReady(GameSession s){
        var c=s.CosmoFiend;
        if(!c.BasesOpen || !LiveRun(c,DateTimeOffset.UtcNow))return false;
        var peers=LinkedPlayers(s);
        if(!c.Link.Complete(peers))return false;
        if(c.Link.Squads==1)return c.Link.Enabled && peers.All(IsWorldBoss);
        return CosmoFiendWarRun.Worlds.All(id=>c.Cleared.Contains(id) ||
            peers.Any(p=>p.DungeonId==id && IsWorldBoss(p) && !p.SettlementStarted)) &&
            peers.Where(p=>p.DungeonId==s.DungeonId || p.PartyId==s.PartyId).All(IsWorldBoss);
    }

    private async Task<bool> RouteRaidLinkAsync(GameSession s,ushort op,byte[] body){
        if(_specialDispatch.Value==s || ModernRun(s) is not {} run || !CurrentPlayer(s))return false;
        if(op==16 && body.Length>=5){
            uint id=BitConverter.ToUInt32(body,0);
            if(run is SiroccoRun doors && SiroccoRun.IsGate(id) && doors.GateRank(id)<=doors.GateProgress){
                await SendAsync(s.Stream,s,1,16,Packets.Fail(20),"raid-door-already-done");
                return true;
            }
            if(run is SiroccoRun {Floor:1} dawn && id>=dawn.FirstGate+4 && id<dawn.FirstGate+7 && !DawnActive(s,dawn)){
                await SendAsync(s.Stream,s,1,16,Packets.Fail(20),"sirocco-dawn-required");
                return true;
            }
            bool unique=run is SiroccoRun ||
                run is CosmoFiendWarRun && (CosmoFiendWarRun.Worlds.Contains(id) || CosmoFiendWarRun.Bases.Contains(id)) ||
                run is OzmaRun && OzmaRun.Phase1Main.Contains(id) ||
                run is PreyRun && (PreyRun.Sanctuaries.Contains(id) || PreyRun.NormalSanctuaries.Contains(id));
            if(run is CosmoFiendWarRun war && CosmoFiendWarRun.Worlds.Contains(id) &&
                war.Link.Contributors.Contains(s.PartyId) && war.Link.Squads>1){
                await SendAsync(s.Stream,s,1,16,Packets.Fail(20),"raid-world-already-cleared");
                return true;
            }
            if(unique && LinkedPlayers(s).Any(p=>p.PartyId!=s.PartyId && Visiting(p) && p.DungeonId==id)){
                await SendAsync(s.Stream,s,1,16,Packets.Fail(20),"raid-route-occupied");
                return true;
            }
        }
        if(op==39 && IsWorldBoss(s) && !s.SettlementStarted && !WorldsReady(s)){
            _log.Write($"DIAG raid-world-wait party={s.PartyId} map={s.MapId}");
            return true;
        }
        if(run is not SiroccoRun r || !SiroccoRun.IsGate(s.DungeonId))return false;
        if(op==654){
            bool valid=GateRoom(s) && LiveRun(r,DateTimeOffset.UtcNow) && body.Length>=9 &&
                BitConverter.ToUInt32(body,0)==203+s.DungeonId-SiroccoRun.GateBase(s.DungeonId) &&
                BitConverter.ToUInt32(body,4)==1 && body[8]==0;
            await SendAsync(s.Stream,s,1,654,valid?Packets.Ack():Packets.Fail(20),"sirocco-gate654");
            if(valid)await SubmitDoorAsync(s);
            return true;
        }
        if(op==39 && !r.GatesOpen && GateRoom(s)){
            if(body.Length>=4 && Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item4==3 && m.Item1==BitConverter.ToUInt32(body,0)))
                await SubmitDoorAsync(s);
            return true;
        }
        return false;
    }

    // N571 identifies participants by the same character IDs as N578.
    // Track delivery per viewer so a panel rebuild can replay active rooms.
    private async Task SyncRaidMarksAsync(GameSession viewer,SiroccoRun run,bool replay=false){
        await viewer.RaidMarkLock.WaitAsync();
        try{
            if(viewer.Stream==null || viewer.Sirocco!=run)return;
            var visible=new Dictionary<int,uint>();
            if(!run.Finished && !run.Failed && !run.InBreak && run.Remaining(DateTimeOffset.UtcNow)>0){
                foreach(var p in LinkedPlayers(viewer)){
                    uint id=p.DungeonId;
                    if(p.Phase!="Dungeon" || p.SettlementStarted || !run.Link.Seats.ContainsKey(p.Selected.Id)
                       || !SiroccoDungeons.IsRaidDungeon(id) || run.Cleared.Contains(id))continue;
                    if(id!=100000550 && (run.Phase==1
                        ? id<run.FirstGate || id>=run.FirstGate+16 || (id-run.FirstGate)/4!=run.Floor
                        : id<run.CoffinStart || id>=run.CoffinStart+14 || Math.Min((id-run.CoffinStart)/4,2u)+4!=run.Floor))continue;
                    visible[p.Selected.Id]=id;
                }
            }
            var previous=viewer.RaidMarks;
            async Task Notify(int who,uint dungeon,bool entered){
                await SendToSessionAsync(viewer,0,571,AntonPackets.Participation((int)dungeon,entered,who),
                    $"sirocco-mark571 viewer={viewer.Selected.Id} char={who} dungeon={dungeon} entered={entered}");
            }
            foreach(var (who,id) in previous)
                if(visible.GetValueOrDefault(who)!=id)await Notify(who,id,false);
            foreach(var (who,id) in visible)
                if(replay || previous.GetValueOrDefault(who)!=id)await Notify(who,id,true);
            previous.Clear();
            foreach(var (who,id) in visible)previous[who]=id;
        }finally{viewer.RaidMarkLock.Release();}
    }

    private async Task BroadcastRaidMarksAsync(GameSession s){
        if(s.Sirocco is not {} run)return;
        foreach(var viewer in LinkedPlayers(s))await SyncRaidMarksAsync(viewer,run);
    }

    private async Task RaidRoomLoadedAsync(GameSession s){
        await BroadcastRaidMarksAsync(s);
        if(s.Prey is {} p && PreyRun.IsSkyNest(s.DungeonId) && !p.NestEntered){
            p.NestEntered=true;
            await RefreshRaidClocksAsync(s,DateTimeOffset.UtcNow);
        }
    }

    private bool DawnActive(GameSession s,SiroccoRun r)=>LinkedPlayers(s).Any(p=>
        Visiting(p) && p.DungeonId==r.FirstGate+7 && !p.SettlementStarted);

    private async Task SendLinkedMapsAsync(GameSession s,object run){
        var state=new AntonRaid();
        void Add(uint id,bool done,bool open)=>state.DungeonStates[(int)id]=done?3:open?0:2;
        switch(run){
            case SiroccoRun phaseTwo when phaseTwo.Phase==2 && phaseTwo.Link.Team:
                state.Symbols[201]=phaseTwo.Floor;
                state.Symbols[105]=1;
                state.Symbols[106]=1;
                state.Symbols[226]=10000*(3-phaseTwo.TrueCoffins)/3;
                await SendToSessionAsync(s,0,570,AntonPackets.Symbols(state),"sirocco-phase2-symbols570");
                for(uint n=0;n<14;n++){
                    uint map=phaseTwo.CoffinStart+n;
                    state.DungeonStates[(int)map]=Math.Min(n/4,2u)+4!=phaseTwo.Floor?2:phaseTwo.Cleared.Contains(map)?3:0;
                }
                break;
            case SiroccoRun r when r.Phase==1 && !r.InBreak && r.Link.Team:
                await SendToSessionAsync(s,0,570,DoorSymbols(r),"raid-gate-symbols570");
                if(r.Floor==1){
                    state.Symbols[211]=DawnActive(s,r)?1:0;
                    await SendToSessionAsync(s,0,570,AntonPackets.Symbols(state),"raid-dawn570");
                }
                uint start=r.FirstGate!=0?r.FirstGate:s.Anton?.HardMode==1?SiroccoRun.HardGate:SiroccoRun.NormalGate;
                if(start==SiroccoRun.HardGate)Add(SiroccoRun.SkyCastle,r.Cleared.Contains(SiroccoRun.SkyCastle),r.Floor==3);
                for(int i=0;i<16;i++){
                    int id=(int)start+i;
                    state.DungeonStates[id]=i/4!=r.Floor?2:r.Cleared.Contains((uint)id)?3:
                        i is 12 or 13 && !LinkedPlayers(s).Any(p=>Visiting(p) && !p.SettlementStarted &&
                            p.DungeonId==(uint)id+2 && p.MapId==SiroccoDungeons.Find(p.DungeonId)?.Boss) ? 1 : 0;
                }
                _log.Write($"DIAG sirocco-floor char={s.Selected.Id} floor={r.Floor} first={start}");
                break;
            case OzmaRun z when !z.InBreak && z.Link.Team:
                foreach(uint id in z.Phase==1?OzmaRun.Phase1Dungeons:OzmaRun.Phase2Dungeons)
                    Add(id,z.Cleared.Contains(id),z.Unlocked.Contains(id));
                break;
            case PreyRun p when p.Link.Team:
                foreach(uint id in p.Phase==1?PreyRun.Phase1Dungeons:PreyRun.Phase2Dungeons)
                    Add(id,p.Cleared.Contains(id),!PreyRun.Phase2Gated.Contains(id) || p.NestEntered);
                break;
            case CosmoFiendWarRun c when c.Link.Team:
                foreach(uint id in CosmoFiendWarRun.Bases.Concat(CosmoFiendWarRun.Worlds))
                    Add(id,c.Cleared.Contains(id),!CosmoFiendWarRun.Worlds.Contains(id)||c.BasesOpen);
                break;
            default:return;
        }
        await SendToSessionAsync(s,0,572,AntonPackets.Dungeons(state),"raid-link572");
    }
}
