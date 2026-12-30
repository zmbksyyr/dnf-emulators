using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// V34 etc/raid/prey/prey.etc. Areas 301..320 are the raid radar symbols,
// town 59 areas 3/4/5 are the deck, tail and head respectively.
internal sealed class PreyFlight
{
    private static readonly int[] SecondCircuit = [317,320,318,320,319,320];
    internal readonly Dictionary<int,uint> Stops = new()
    {
        [301]=4995,[305]=4996,[309]=4997,[313]=4998,
        [317]=5002,[318]=4999,[319]=5001,[320]=5003
    };
    private readonly Dictionary<uint,DateTimeOffset> towers=new(), retry=new();
    private DateTimeOffset nestExpires;
    internal int From, Index, Hp=10000, PhaseOneHp=10000;
    internal bool Second, FailureSent;
    internal int Target => Second ? SecondCircuit[Index] : 301+Index;
    internal int Speed => Second ? 10 : 15;
    internal DateTimeOffset Arrival, LastDrain;
    private DateTimeOffset frozenUntil,merchantUntil,gardenReopens;
    internal DateTimeOffset GroggyUntil;
    internal bool InBossRoom, NestIncoming;
    internal readonly HashSet<uint> PendingSupportExit=new();
    private readonly Dictionary<uint,DateTimeOffset> wiped=new(), grounded=new();
    private readonly Dictionary<uint,int> coins=new();
    internal int Used(uint party)=>coins.GetValueOrDefault(party);
    internal void Revive(uint party){coins[party]=Used(party)+1;wiped.Remove(party);}
    // The dungeon HUD has its own countdown. Anchor it to the squad landing,
    // not the last C37, so a slow peer and later rooms keep the same deadline.
    private readonly Dictionary<uint,(uint Dungeon,DateTimeOffset At)> landings=new();
    internal static int DungeonLimit(uint dungeon)=>dungeon switch {
        4988 or 4989 or 4990=>240,
        >=4991 and <=4999 or 5001 or 5002=>300,
        5003=>420,
        _=>0
    };
    internal void Land(uint party,uint dungeon,DateTimeOffset now){
        coins.Remove(party);wiped.Remove(party);
        landings[party]=(dungeon,now);
    }
    internal int? DungeonSeconds(uint party,uint dungeon,DateTimeOffset now){
        int limit=DungeonLimit(dungeon);
        if(limit==0 || !landings.TryGetValue(party,out var entry) || entry.Dungeon!=dungeon)return null;
        return (int)Math.Clamp(entry.At.ToUnixTimeSeconds()+limit-now.ToUnixTimeSeconds(),0,limit);
    }
    internal bool CanBoardGate(uint party,DateTimeOffset now)=>grounded.GetValueOrDefault(party)<=now;
    internal bool ReadyForNest(GameSession[] party,DateTimeOffset now)=>
        party.All(p=>retry.GetValueOrDefault((uint)p.Selected.Id)<=now);
    internal void EnterNest(DateTimeOffset now)=>nestExpires=now.AddSeconds(DungeonLimit(5003));
    internal void Leave(GameSession[] party,uint dungeon,PreyRun run,DateTimeOffset now,bool voluntary)
    {
        wiped.Remove(party[0].PartyId);
        landings.Remove(party[0].PartyId);
        if(voluntary)grounded[party[0].PartyId]=now.AddSeconds(20);
        if(voluntary && dungeon is 4988 or 4989 or 4990){
            Hp=Math.Max(0,Hp-1300);
            foreach(int slot in Stops.Where(pair=>pair.Value==dungeon).Select(pair=>pair.Key).ToArray())Stops.Remove(slot);
        }
        if(PreyRun.IsSkyNest(dungeon) && !run.Finished){
            foreach(var player in party)retry[(uint)player.Selected.Id]=now.AddSeconds(90);
            nestExpires=default;
            NestIncoming=InBossRoom=run.NestEntered=false;
            GroggyUntil=default;
            PendingSupportExit.UnionWith([4999u,5001u]);
        }
    }
    internal bool WipeExpired(uint party,bool allDead,DateTimeOffset now)
    {
        if(!allDead){wiped.Remove(party);return false;}
        // Preserve a resurrection window after the last member reports death.
        wiped.TryAdd(party,now.AddSeconds(10));
        return now>=wiped[party];
    }
    internal void OnClear(uint id,DateTimeOffset now)
    {
        if(PreyRun.IsSanctuary(id))merchantUntil=now.AddSeconds(30);
        if(id==5002){frozenUntil=now.AddSeconds(360);LastDrain=frozenUntil;gardenReopens=now.AddSeconds(330);}
        if(id is 4988 or 4989 or 4990){
            foreach(int slot in Stops.Where(pair=>pair.Value==id).Select(pair=>pair.Key).ToArray())Stops.Remove(slot);
        }
        if(id is 4993 or 4994)towers[id]=now.AddSeconds(360);
        if(id==4999)GroggyUntil=now.AddSeconds(30);
    }
    internal bool RefreshTimedState(PreyRun run,DateTimeOffset now)
    {
        bool changed=false;
        if(!Second)foreach(var tower in towers.Keys.ToArray()){
            if(now<towers[tower])continue;
            if(run.Cleared.Contains(tower))run.Reopen(tower);
            else {
                var empty=Enumerable.Range(301,16).Where(i=>!Stops.ContainsKey(i)).ToArray();
                var available=Enumerable.Range(4988,3).Select(i=>(uint)i).Where(id=>!Stops.ContainsValue(id)).ToArray();
                if(empty.Length>0 && available.Length>0){
                    uint id=available[Random.Shared.Next(available.Length)];
                    run.Reopen(id);
                    Stops[empty[Random.Shared.Next(empty.Length)]]=id;
                }
            }
            towers[tower]=now.AddSeconds(180);
            changed=true;
        }
        if(nestExpires!=default && now>=nestExpires){
            nestExpires=default;
            if(run.NestEntered)PendingSupportExit.Add(5003);
            changed=true;
        }
        if(merchantUntil!=default && now>=merchantUntil){merchantUntil=default;changed=true;}
        if(gardenReopens!=default && now>=gardenReopens){
            gardenReopens=default;run.Reopen(5002);changed=true;
        }
        if(GroggyUntil!=default && now>=GroggyUntil){
            GroggyUntil=default;
            if(run.NestEntered)PendingSupportExit.Add(5003);
            changed=true;
        }
        return changed;
    }
    internal PreyFlight(DateTimeOffset now)
    {
        var open=Enumerable.Range(301,16).Where(i=>!Stops.ContainsKey(i)).ToArray();
        Random.Shared.Shuffle(open);
        uint[] encounters=[4988,4989,4990];
        Random.Shared.Shuffle(encounters);
        uint[] supports=[4991,4992,4993,4994,encounters[0],encounters[1]];
        for(int i=0;i<supports.Length;i++)Stops[open[i]]=supports[i];
        towers[4993]=towers[4994]=now.AddSeconds(180);
        // Start delay is also the approach to the first sanctuary.
        LastDrain=Arrival=now.AddSeconds(15);
    }
    internal void NextPhase(DateTimeOffset now)
    {
        Second=true;
        From=Index=0;
        PhaseOneHp=Hp;
        Hp=10000; // Phase 2 uses a separate spirit gauge.
        frozenUntil=now.AddSeconds(30);
        LastDrain=Arrival=frozenUntil.AddSeconds(10);
    }
    internal bool Drain(DateTimeOffset now)
    {
        int elapsed=(int)(now-LastDrain).TotalSeconds;
        if(elapsed<=0)return false;
        LastDrain=LastDrain.AddSeconds(elapsed);
        Hp=Math.Max(0,Hp-elapsed*(Second?17:2));
        return true;
    }
    internal void Advance()
    {
        From=Target;
        Index=(Index+1)%(Second?SecondCircuit.Length:16);
        Arrival=Arrival.AddSeconds(Speed);
    }
    // AREA_n is the dungeon id. AREA_n_DGN_TYPE independently paints the
    // label and the unrevealed (question mark) card in the native radar.
    internal static int RadarType(uint id) => id switch {
        4993 or 4994=>1, 4991 or 4992=>2, 4988 or 4989 or 4990=>3,
        >=4995 and <=4998=>4, _=>0
    };
    internal string StopName(int station)
    {
        if(station is <301 or >320)return "";
        if(station>=317)return station switch{317=>"大庭院",318=>"观测塔",319=>"激战地",_=>"伊希斯"};
        string label=RadarType(Stops.GetValueOrDefault(station)) switch {
            1=>"魔塔",2=>"庭院",3=>"阻击",4=>"圣地",_=>""
        };
        return $"{station-300}号{label}";
    }
    internal static uint Gate(uint id) =>
        id is 4988 or 4989 or 4990 or 5003 ? 5u : 4u;
    internal void Project(AntonRaid state,PreyRun run,DateTimeOffset now,bool snapshot)
    {
        var sym=state.Symbols;
        sym[201]=Hp;
        sym[206]=now<frozenUntil?1:0;
        sym[207]=Hp>6000?3:Hp>2000?2:1;
        if(!snapshot)return;
        if(Second){
            sym[105]=1;sym[106]=1;sym[208]=PhaseOneHp;
            // N570 merges individual keys. Explicitly retire the outer ring,
            // including its card types, when the radar moves to the interior.
            for(int station=301;station<=316;station++){
                sym[station]=0;
                sym[station+100]=0;
            }
        }else sym[107]=1;
        sym[140]=1;
        sym[202]=Speed;sym[203]=From;sym[204]=Target;
        sym[205]=checked((int)Arrival.ToUnixTimeSeconds());
        sym[210]=sym[212]=run.Finished?0:10000;
        sym[217]=InBossRoom && !run.Finished?1:0;
        sym[215]=0;
        sym[216]=NestIncoming && !run.Finished?1:0;
        // V34 HP INFO uses symbols 50..64. A missing value reads as zero
        // even when the server has an open dungeon at this station.
        for(int key=50;key<=64;key++){
            uint id=(uint)(key+(key<62?4938:4939));
            sym[key]=run.Cleared.Contains(id)?0:id is >=4991 and <=4998?1:9999;
        }
        sym[213]=GroggyUntil!=default?1:0;
        sym[225]=run.NestEntered && run.Cleared.Contains(5001)?1:0;
        sym[150]=merchantUntil!=default?1:0;
        sym[224]=run.CourtyardsCleared;
        int first=Second?317:301;
        for(int i=first;i<=(Second?320:316);i++)
        {
            var dungeon=Stops.GetValueOrDefault(i);
            sym[i]=run.Cleared.Contains(dungeon)?0:(int)dungeon;
            // Always send zeros too, so a removed interception or a cleared
            // sanctuary cannot leave a stale question mark at an empty stop.
            if(!Second)sym[i+100]=RadarType((uint)sym[i]);
        }
    }
}

public sealed partial class GameServer
{
    private bool PreyCanMove(GameSession s,byte[] body)
    {
        uint next=body[4];
        // Native Prey changes scenes itself via C36 after initializing its HUD.
        // An unsolicited N23/N24 during setMap can reenter the loading path.
        if(s.Area==2)return s.Phase=="Town" && s.Town==59 && BitConverter.ToUInt32(body,0)==59 && next==3;
        return s.Phase=="Town" && s.Town==59 && BitConverter.ToUInt32(body,0)==59 &&
            next is 3 or 4 or 5 && (next==3 || s.Prey!.Flight!.CanBoardGate(s.PartyId,DateTimeOffset.UtcNow)) &&
            (s.Area==3 || next==3 || s.Area==next) &&
            (next==3 || s.Area==next || LinkedPlayers(s).Count(p=>p!=s && p.Phase=="Town" && p.Town==59 && p.Area==next)<4);
    }

    private async Task BoardPreyAsync(GameSession p)
    {
        p.ChannelEntryAreaPending=false;
        p.Town=59;p.Area=3;p.X=1100;p.Y=165;p.Dir=5;
        p.KnownTownActors.Clear();
        await SendTownAreaAsync(p.Stream,p);
    }

    private async Task SendPreyFlightAsync(GameSession viewer,PreyRun run,DateTimeOffset now,bool snapshot)
    {
        var state=new AntonRaid();
        run.Flight!.Project(state,run,now,snapshot);
        await SendToSessionAsync(viewer,0,570,AntonPackets.Symbols(state),snapshot?"prey-flight570":"prey-bird-hp570");
    }

    // The regular command gate serializes all sockets, including idle timer ticks.
    // Claim a station before dispatching selects, which may themselves run a timer.
    private async Task TickPreyFlightAsync(GameSession viewer,PreyRun run,DateTimeOffset now)
    {
        if(run.Flight is not {} f || run.Finished || f.FailureSent || !CurrentPlayer(viewer))return;
        run.Tick(now);
        bool hpChanged=f.Drain(now);
        if(viewer.Phase=="Town" && viewer.Town==59 && viewer.Area==2 && !run.Failed &&
           now>=run.StartedAt.AddSeconds(4)){
            await BoardPreyAsync(viewer);
        }
        if(!run.Failed && !hpChanged && now<f.Arrival && f.PendingSupportExit.Count==0)return;
        var live=LinkedPlayers(viewer).Where(p=>p.Prey==run).ToArray();
        bool moved=f.RefreshTimedState(run,now);
        var forced=f.PendingSupportExit.ToHashSet();
        f.PendingSupportExit.Clear();
        foreach(var group in live.GroupBy(p=>p.PartyId))
        {
            var squad=SpecialMembers(group.First());
            bool ready=squad.Length>0 && squad.Length==group.First().SpecialRunMembers &&
                squad.All(p=>p.Prey==run && p.Phase=="Dungeon" && p.DungeonId==group.First().DungeonId && !p.SettlementStarted);
            if(forced.Contains(group.First().DungeonId) && !ready && group.Any(p=>p.Phase=="DungeonSelect"))
                f.PendingSupportExit.Add(group.First().DungeonId);
            bool lost=f.WipeExpired(group.Key,ready && squad.All(p=>p.PlayerDead),now);
            if(!ready || !lost && !forced.Contains(group.First().DungeonId))continue;
            _log.Write($"DIAG prey-return party={group.Key} wiped={lost} dungeon={squad[0].DungeonId}");
            await RetreatSpecialPartyAsync(squad[0].Stream,squad[0],"prey-return",[1,2,1]);
            moved=true;
        }
        while(!run.Failed && f.Hp>0 && now>=f.Arrival)
        {
            int station=f.Target;
            uint dungeon=f.Stops.GetValueOrDefault(station);
            f.Advance();
            moved=true;
            if(dungeon==0 || !run.CanEnter(dungeon,now) ||
               live.Any(p=>p.DungeonId==dungeon && p.Phase is "Dungeon" or "DungeonSelect"))continue;
            uint gate=PreyFlight.Gate(dungeon);
            bool entered=false;
            foreach(var group in live.GroupBy(p=>p.PartyId))
            {
                var party=SpecialMembers(group.First());
                if(!f.CanBoardGate(group.Key,now) || dungeon==5003 && !f.ReadyForNest(party,now) || party.Length==0 || party.Length!=group.First().SpecialRunMembers ||
                   !party.All(p=>p.Prey==run && p.SpecialRunPartyId==group.Key && p.Phase=="Town" &&
                                  p.Town==59 && p.Area==gate))continue;
                await _partyGate.WaitAsync();
                try
                {
                    f.Land(group.Key,dungeon,now);
                    if(PreyRun.IsSkyNest(dungeon)){
                        f.EnterNest(now);
                        run.Reopen(4999);run.Reopen(5001);
                        f.NestIncoming=f.InBossRoom=false;f.GroggyUntil=default;
                    }
                    foreach(var p in party)
                        await SendToSessionAsync(p,0,27,new byte[47],"prey-landing27");
                    foreach(var p in party)
                        await SpecialDispatchAsync(p,"prey-flight",16,[..BitConverter.GetBytes(dungeon),0]);
                    entered=party.All(p=>p.DungeonId==dungeon && p.Phase=="DungeonSelect");
                    _log.Write($"DIAG prey-land station={station} gate={gate} dungeon={dungeon} party={group.Key} members={party.Length} entered={entered}");
                }
                finally{_partyGate.Release();}
                break;
            }
            if(dungeon is 4988 or 4989 or 4990){
                if(!entered)f.Hp=Math.Max(0,f.Hp-1300);
                if(!entered)f.Stops.Remove(station);
            }
        }
        if(f.Hp==0)run.Failed=true;
        if(run.Failed)
        {
            f.FailureSent=true;
            await RefreshRaidClocksAsync(viewer,now);
            return;
        }
        foreach(var p in live){
            if(moved)await SendLinkedMapsAsync(p,run);
            else await SendPreyFlightAsync(p,run,now,false);
        }
    }
}
