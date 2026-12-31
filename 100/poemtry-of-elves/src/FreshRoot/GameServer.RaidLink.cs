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
    internal readonly Dictionary<int,uint> Seats=new();
    internal readonly HashSet<uint> Contributors=new();
    internal readonly Dictionary<int,(string Account, DateTimeOffset Until, Guid Debit)> Returns=new();
    internal readonly Dictionary<int,int> Order=new();
    internal bool Team=>Seats.Count>1;
    internal int Squads=>Seats.Values.Distinct().Count();
    internal void Start(GameSession[] party, PartyHub hub){
        foreach(var squad in party.Select(p=>p.PartyId).Distinct()){
            int index=0;
            foreach(var seat in hub.Members(squad))Order[(int)seat.Item2]=index++;
        }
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
               !((run is SiroccoRun && raid.RaidType==6)||(run is OzmaRun && raid.RaidType==7)||
                 (run is PreyRun {Flight:not null} prey && raid.RaidType==3 &&
                    LivePreyMember(s,prey,s.GamePort) && slot<=2 && PreyPingTarget(prey,target))) ||
               !LiveRun(run,DateTimeOffset.UtcNow) || action is <0 or >1 || slot is <0 or >7 ||
               (run is not PreyRun && action==0 && target is <0 or >255)){
                await SendToSessionAsync(s,1,1634,Packets.Fail(20),$"raid-marker-invalid action={action} slot={slot} target={target}");
                return;
            }
            byte[] notice=[raid.RaidType,1,0,0,0,..body];
            await SendToSessionAsync(s,1,1634,Packets.Ack(),"raid-marker-ack1634");
            // Prey uses PVF AREA symbols (e.g. 317 for the Grand Garden).
            // Keep the original ping and give the party an explicit destination.
            string? hint=run is PreyRun {Flight:{} flight}
                ? (target==-1 ? $"团长取消了{PreyColor(slot)}标记" : $"团长标记  {PreyColor(slot)}  {flight.StopName(target)}")
                : null;
            foreach(var peer in LinkedPlayers(s).Where(p=>p.Anton==raid)){
                await SendToSessionAsync(peer,0,1786,notice,$"raid-marker1786 char={peer.Selected.Id} action={action} slot={slot} target={target}");
                if(hint!=null)await SendToSessionAsync(peer,0,12,PreyFeed(hint),"prey-ping12");
            }
        }finally{_partyGate.Release();}
    }

    // N578 kind 3 binds the local raid ID before the client handles N574.
    private async Task BindRaidRosterAsync(GameSession peer,AntonPackets.Seat[] roster){
        if(peer.Anton?.RaidType is not (2 or 3 or 6 or 7))return;
        await SendToSessionAsync(peer,0,578,AntonPackets.Modify(peer.Anton,peer.Selected,3,roster),
            $"raid-bind578 char={peer.Selected.Id} raid={peer.Anton.Id} seats={roster.Length}");
    }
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
    private AntonPackets.Seat[] DisplayRoster(GameSession s){
        var real=RaidRoster(s);
        return s.Anton?.RaidType is 2 or 3 or 6 or 7 ? real.OrderBy(x=>x.Squad).ThenBy(x=>x.Position).ToArray() : real;
    }
    private static bool DoorsReady(SiroccoRun r,GameSession[] peers){
        if(r.GatesOpen || r.FirstGate==0 || r.Phase!=1 || r.InBreak || !r.Link.Complete(peers))return false;
        var groups=peers.GroupBy(p=>p.PartyId).ToArray();
        if(groups.Length!=4)return false;
        var occupied=new HashSet<uint>();
        foreach(var group in groups){
            uint id=group.First().DungeonId;
            if(!occupied.Add(id) || !r.CorrectSet(id) ||
                group.Any(p=>!GateRoom(p) || p.DungeonId!=id))return false;
        }
        return occupied.Count>0;
    }
    private static byte[] DoorSymbols(SiroccoRun r,bool reset=false){
        var packet=new AntonRaid();
        packet.Symbols[201]=r.Floor;
        SiroccoPursuitSymbols(r,packet);
        packet.Symbols[202]=reset?1:0;
        for(uint i=0;i<4;i++){
            packet.Symbols[203+(int)i]=r.Symbols[203+i];
            packet.Symbols[232+(int)i]=r.Symbols[232+i];
        }
        return AntonPackets.Symbols(packet);
    }
    // The gatekeeper reads GATE1..4 OBJECT on its first action, before C37.
    // Reassert only the object counts, never the kill or reset triggers.
    private async Task SendGateObjectsBeforeSpawnAsync(GameSession s){
        if(s.Sirocco is not {Link.Team:true,Phase:1,InBreak:false,Finished:false,Failed:false,GatesOpen:false} r ||
           r.FirstGate!=SiroccoRun.HardGate || !SiroccoRun.IsGate(s.DungeonId) || !r.CorrectSet(s.DungeonId) ||
           SiroccoDungeons.Find(s.DungeonId)?.Boss!=s.MapId)return;
        var objects=new AntonRaid();
        for(int i=0;i<4;i++)objects.Symbols[232+i]=r.Symbols[232u+(uint)i];
        await SendToSessionAsync(s,0,570,AntonPackets.Symbols(objects),
            $"sirocco-gate-objects570 viewer={s.Selected.Id} map={s.MapId} count={r.GateRank(s.DungeonId)}");
    }
    private async Task BroadcastDoorsAsync(SiroccoRun r,GameSession[] peers,bool reset=false){
        var packet=DoorSymbols(r,reset);
        foreach(var p in peers)
            await SendToSessionAsync(p,0,570,packet,"sirocco-link570");
    }
    private async Task ResetDoorSignalAsync(SiroccoRun r,GameSession[] peers,bool alreadyReset=false){
        if(!alreadyReset)r.ResetGates();
        await BroadcastDoorsAsync(r,peers,true);
        await BroadcastDoorsAsync(r,peers);
        _log.Write($"DIAG sirocco-door-reset raid={r.Id} resets={r.ResetCount}");
    }
    private async Task SubmitDoorAsync(GameSession s){
        var r=s.Sirocco;
        var peers=LinkedPlayers(s);
        var now=DateTimeOffset.UtcNow;
        if(!LiveRun(r,now) || r.GatesOpen)return;
        if(!DoorsReady(r,peers)){
            await ResetDoorSignalAsync(r,peers);
            return;
        }
        uint gate=s.DungeonId;
        if(r.GateRank(gate)<=r.GateProgress)return; // duplicate report from a teammate
        if(!r.Signal(gate,now)){
            await ResetDoorSignalAsync(r,peers,true);
            return;
        }
        _log.Write($"DIAG sirocco-door raid={r.Id} gate={gate} progress={r.GateProgress}");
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
        if(c.Link.Squads==1)return false;
        return CosmoFiendWarRun.Worlds.All(id=>c.Cleared.Contains(id) ||
            peers.Any(p=>p.DungeonId==id && IsWorldBoss(p) && !p.SettlementStarted)) &&
            peers.Where(p=>p.DungeonId==s.DungeonId || p.PartyId==s.PartyId).All(IsWorldBoss);
    }

    private async Task<bool> RouteRaidLinkAsync(GameSession s,ushort op,byte[] body){
        if(_specialDispatch.Value==s || ModernRun(s) is not {} run || !CurrentPlayer(s))return false;
        if(op==654 && run is PreyRun {Flight:not null} prey)
            return await HandlePreyNestSignalAsync(s,prey,body);
        if(run is OzmaRun encounter && await RouteOzmaThroneAsync(s,encounter,op,body))return true;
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
                run is CosmoFiendWarRun {Field:not null} && CosmoFiendWarRun.IsRaidMap(id) ||
                run is CosmoFiendWarRun && (CosmoFiendWarRun.Worlds.Contains(id) || CosmoFiendWarRun.Bases.Contains(id)) ||
                run is OzmaRun && (OzmaRun.Phase1Main.Contains(id) || OzmaRun.Phase2Dungeons.Contains(id)) ||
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
        if(op==39 && IsWorldBoss(s) && !s.SettlementStarted &&
           (!WorldsReady(s) || (s.CosmoFiend.Link.Team && !s.CosmoFiend.BossExposed(s.DungeonId)))){
            _log.Write($"DIAG raid-world-wait party={s.PartyId} map={s.MapId}");
            return true;
        }
        if(run is SiroccoRun si && op==654 && await HandleSiroccoCoffinSignal(s,si,body))return true;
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

    // V34 resolves the chat badge from the FIRST member of each N571 row.
    // A row may cover one squad only, even if two squads use the same map.
    private static bool RaidVisitOpen(object run,uint id) {
        switch(run) {
            case OzmaRun z:
                return !z.InBreak && !z.Cleared.Contains(id) &&
                    (z.Phase==1?OzmaRun.Phase1Dungeons:OzmaRun.Phase2Dungeons).Contains(id);
            case SiroccoRun r:
                if(r.InBreak || !SiroccoDungeons.IsRaidDungeon(id) || r.Cleared.Contains(id))return false;
                if(r.TrialMode)return r.TrialOpen(id);
                return (id==SiroccoRun.SkyCastle && r.FirstGate==SiroccoRun.HardGate && r.Floor==3) || (r.Phase==1
                    ? id>=r.FirstGate && id<r.FirstGate+16 && (id-r.FirstGate)/4==r.Floor
                    : id>=r.CoffinStart && id<r.CoffinStart+14 && Math.Min((id-r.CoffinStart)/4,2u)+4==r.Floor);
            case PreyRun p:
                return !p.Cleared.Contains(id) && (p.Phase==1?PreyRun.IsPhase1(id):PreyRun.IsPhase2(id));
            case CosmoFiendWarRun c:
                return CosmoFiendWarRun.IsRaidMap(id) && !c.Cleared.Contains(id);
            default:return false;
        }
    }

    private async Task SyncRaidMarksAsync(GameSession viewer,object raidRun,bool replay=false){
        await viewer.RaidMarkLock.WaitAsync();
        try{
            if(viewer.Stream==null || !ReferenceEquals(ModernRun(viewer),raidRun))return;
            var link=RaidIdentity(raidRun).Link;
            if(link==null || (!link.Team && raidRun is not SiroccoRun))return;
            var visible=new Dictionary<int,uint>();
            // Keep Fiend War markers on the actual occupants until C42 moves
            // them to town. Closing the entrance does not move the squad.
            bool fiend=raidRun is CosmoFiendWarRun {Failed:false};
            if(LiveRun(raidRun,DateTimeOffset.UtcNow) || raidRun is CosmoFiendWarRun {Finished:true,Failed:false}){
                foreach(var party in LinkedPlayers(viewer).GroupBy(p=>p.PartyId)){
                    uint id=party.First().DungeonId;
                    if(!(fiend ? CosmoFiendWarRun.IsRaidMap(id) : RaidVisitOpen(raidRun,id)) ||
                       !party.All(p=>link.Seats.GetValueOrDefault(p.Selected.Id)==p.PartyId &&
                           (raidRun is not OzmaRun z || BattleMember(p,z,viewer.GamePort)) &&
                           Visiting(p) && (fiend || !p.SettlementStarted) && p.DungeonId==id))continue;
                    foreach(var peer in party)visible[peer.Selected.Id]=id;
                }
            }
            var previous=viewer.RaidMarks;
            if(viewer.RaidMarkInstance!=link.Instance){
                previous.Clear();
                viewer.RaidMarkInstance=link.Instance;
                viewer.OzmaMembersPacket=null;
                viewer.OzmaBattlePacket=null;
                viewer.FiendWarSymbols=null;
                viewer.FiendWarAreas.Clear();
                viewer.FiendWarPhase=0;
            }
            var label=raidRun switch {OzmaRun=>"ozma",SiroccoRun=>"sirocco",PreyRun=>"prey",_=>"cosmo"};
            async Task Delta(Dictionary<int,uint> current, Dictionary<int,uint> other, bool entering){
                // N571 appends. Do not resend an unchanged row on a panel refresh.
                var changes=current.Where(kv=>other.GetValueOrDefault(kv.Key)!=kv.Value);
                foreach(var g in changes.GroupBy(kv=>(Room:kv.Value,Party:link.Seats.GetValueOrDefault(kv.Key)))){
                    var ids=g.Select(kv=>kv.Key).OrderBy(id=>link.Order.GetValueOrDefault(id)).ThenBy(id=>id).ToArray();
                    var data=new List<byte>{1};
                    Wire.PutU32(data,g.Key.Room);
                    data.Add(entering?(byte)1:(byte)0);
                    data.Add(checked((byte)ids.Length));
                    foreach(var id in ids)Wire.PutU16(data,(ushort)id);
                    await SendToSessionAsync(viewer,0,571,data.ToArray(),
                        $"{label}-mark571 viewer={viewer.Selected.Id} party={g.Key.Party} members={string.Join(",",ids)} dungeon={g.Key.Room} entered={entering}");
                    if(entering && g.Key.Party!=viewer.PartyId && raidRun is PreyRun {Flight:{} route} &&
                       !other.Any(v=>v.Value==g.Key.Room && link.Seats.GetValueOrDefault(v.Key)==g.Key.Party))
                        await SendPreyEntryAsync(viewer,route,ids[0],g.Key.Room);
                }
            }
            if(raidRun is OzmaRun team)await SendOzmaMembersAsync(viewer,team,replay);
            if(raidRun is PreyRun {Flight:not null} flight)
                await SendPreyMembersAsync(viewer,flight,replay);
            await Delta(previous,visible,false);
            await Delta(visible,previous,true);
            if(raidRun is OzmaRun oz)await SendOzmaBattleRowsAsync(viewer,oz,visible,replay);
            if(raidRun is CosmoFiendWarRun war)await SendFiendWarProgressAsync(viewer,war,visible,replay);
            else if(raidRun is SiroccoRun si)await SiroccoBattleRows(viewer,si,visible,replay);
            else if(raidRun is PreyRun {Flight:not null} normal)
                await SendPreyRowsAsync(viewer,normal,visible,replay);
            previous.Clear();
            foreach(var (who,id) in visible)previous[who]=id;
        }finally{viewer.RaidMarkLock.Release();}
    }

    private async Task BroadcastRaidMarksAsync(GameSession s){
        var run=ModernRun(s);
        if(run is not (SiroccoRun or OzmaRun or PreyRun or CosmoFiendWarRun))return;
        foreach(var viewer in LinkedPlayers(s)){
            // C16 can end the intermission before the first C37 or clock tick.
            if(run is OzmaRun {Phase:2,InBreak:false} && viewer.RaidClockPhase!=1)
                await SendRaidClockAsync(viewer,DateTimeOffset.UtcNow,force:false);
            else await SyncRaidMarksAsync(viewer,run);
        }
    }

    private async Task RaidRoomLoadedAsync(GameSession s){
        if(s.CosmoFiend is {Link.Team:true} && s.FiendWarSymbols!=null){
            // The new scene needs both recovery values as well as the HUD,
            // even if the lobby already saw the same HP values.
            if(IsWorldBoss(s))s.FiendWarSymbols[95]=s.FiendWarSymbols[96]=-1;
            s.FiendWarSymbols[110]=s.FiendWarSymbols[111]=-1;
        }
        if(s.CosmoFiend is {Link.Team:true} war && IsWorldBoss(s) && WorldsReady(s)){
            var members=LinkedPlayers(s);
            if(members.All(p=>IsWorldBoss(p) && p.SpecialPeerReadyMap==p.MapId && !p.SettlementStarted))
                lock(war)war.StartPatterns();
        }
        if(s.Ozma is {Phase:2} z && OzmaRun.Phase2Throne.Contains(s.DungeonId))
            foreach(var viewer in LinkedPlayers(s))await SendOzmaStatusAsync(viewer,z);
        await BroadcastRaidMarksAsync(s);
        if(s.Prey is {Flight:not null,Finished:false,Failed:false} active && s.Phase=="Dungeon"){
            // Scene construction drops the relative timer. N574 would rebuild the
            // whole battle UI, so restore only the remaining seconds on C37.
            int remaining=checked((int)active.Remaining(DateTimeOffset.UtcNow));
            await SendToSessionAsync(s,0,584,AntonPackets.Remaining(0,remaining),$"prey-scene584 left={remaining}");
        }
        if(s.Prey is {} p && PreyRun.IsSkyNest(s.DungeonId)){
            bool boss=s.MapId==306001666;
            if(!p.NestEntered || p.Flight is {} bird && bird.InBossRoom!=boss){
                p.NestEntered=true;
                if(p.Flight!=null)p.Flight.InBossRoom=boss;
                await RefreshRaidClocksAsync(s,DateTimeOffset.UtcNow);
            }
        }
    }

    private bool DawnActive(GameSession s,SiroccoRun r)=>LinkedPlayers(s).Any(p=>
        Visiting(p) && p.DungeonId==r.FirstGate+7 && !p.SettlementStarted);

    private async Task SendLinkedMapsAsync(GameSession s,object run,bool startSiroccoPhase2=false,bool preyFlightSent=false){
        if(run is SiroccoRun {Finished:true} or SiroccoRun {Failed:true})return;
        var state=new AntonRaid();
        void Add(uint id,bool done,bool open)=>state.DungeonStates[(int)id]=done?3:open?0:2;
        switch(run){
            case SiroccoRun phaseTwo when phaseTwo.Phase==2 && phaseTwo.Link.Team:
                state.Symbols[201]=phaseTwo.Floor;
                // 1PHASE SUCCESS and 2PHASE INIT are events, not persistent map state.
                if(startSiroccoPhase2){
                    state.Symbols[105]=1;
                    state.Symbols[106]=1;
                }
                state.Symbols[226]=10000;
                SiroccoCoffinSymbols(s,phaseTwo,state);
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
                    if(start==SiroccoRun.HardGate && i is 12 or 13){state.DungeonStates[id]=SiroccoSupportState(s,r,i);continue;}
                    state.DungeonStates[id]=i/4!=r.Floor?2:r.Cleared.Contains((uint)id)?3:
                        i is 12 or 13 && !LinkedPlayers(s).Any(p=>Visiting(p) && !p.SettlementStarted &&
                            p.DungeonId==(uint)id+2 && p.MapId==SiroccoDungeons.Find(p.DungeonId)?.Boss) ? 1 : 0;
                }
                _log.Write($"DIAG sirocco-floor char={s.Selected.Id} floor={r.Floor} first={start}");
                break;
            // 希洛克引导/单人（非团队）：按 sirocco.etc [SINGLE RAID PHASE] 流程逐层开放：
            //   一阶段 0:387 / 1:391-394 / 2:395,397 / 3:399,401(终图)；
            //   二阶段 4:403 / 5:407,409 / 6:414,415 -> 414 清后 416 -> 416 清后 411(真棺终图)。
            // 客户端地图面板按 N570 符号 201(FLOOR) 切层，再按 N572 地图状态放行入场。
            case SiroccoRun r when r.TrialMode:
                uint b=r.TrialOffset;
                state.Symbols[201]=r.TrialFloor;
                if(r.Phase==2){
                    state.Symbols[105]=1;state.Symbols[106]=1;state.Symbols[226]=10000;
                    state.Symbols[225]=0; // SIROCO GROGGY
                    state.Symbols[230]=r.Cleared.Contains(100000414u+b)?1:0; // MATCHING SIROCO TYPE
                    state.Symbols[240]=r.TrialFloor>=6?1:0; // TRUECOFFIN1 ENTER BOSS MAP
                }
                await SendToSessionAsync(s,0,570,AntonPackets.Symbols(state),"sirocco-guide-symbols570");
                for(uint id=100000387+b;id<=100000416+b;id++){
                    bool done=r.Cleared.Contains(id),open=r.TrialOpen(id);
                    byte status=done?(byte)3:open?(byte)0:(byte)2;
                    // sirocco.etc 第 6 层将 416/411-413 置为 close(1)，407-410 置为 hide(2)；
                    // 第 5 层 408/410 固定为 clear(3)。
                    if(r.Phase==2 && r.TrialFloor==6){
                        if(!done && !open && (id==100000416u+b || (id>=100000411u+b && id<=100000413u+b)))status=1;
                        if(id>=100000407u+b && id<=100000410u+b)status=2;
                    }else if(r.Phase==2 && r.TrialFloor==5 && (id==100000408u+b || id==100000410u+b))status=3;
                    state.DungeonStates[(int)id]=status;
                }
                break;
            case OzmaRun z when !z.InBreak && z.Link.Team:
                foreach(uint id in z.Phase==1?OzmaRun.Phase1Dungeons:OzmaRun.Phase2Dungeons)
                    Add(id,z.Cleared.Contains(id),z.Unlocked.Contains(id));
                break;
            case PreyRun p when p.Link.Team || p.Flight!=null:
                if(p.Flight!=null && !preyFlightSent)await SendPreyFlightAsync(s,p,DateTimeOffset.UtcNow,true);
                foreach(uint id in p.Phase==1?PreyRun.Phase1Dungeons:PreyRun.Phase2Dungeons)
                    if(p.Flight==null || id<10000)Add(id,p.Cleared.Contains(id),!PreyRun.Phase2Gated.Contains(id) || p.NestEntered);
                break;
            case CosmoFiendWarRun c when c.Link.Team:
                for(uint id=291100339;id<=291100364;id++)
                    Add(id,c.Cleared.Contains(id),!CosmoFiendWarRun.Worlds.Contains(id)||c.BasesOpen);
                break;
            default:return;
        }
        await SendToSessionAsync(s,0,572,AntonPackets.Dungeons(state),"raid-link572");
        if(run is OzmaRun instance)await SendOzmaStatusAsync(s,instance);
    }
}
