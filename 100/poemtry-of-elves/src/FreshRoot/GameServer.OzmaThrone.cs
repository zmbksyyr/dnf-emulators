using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    // The three gates are lanes of one encounter. Damage is in 1/10000 of total HP.
    private readonly int[] _throneDamage = new int[3];
    private int _throneHp = 10000;
    private readonly int[] _laneRevives = new int[3];
    internal void ResetThroneRevives(uint lane){
        if(Phase2Throne.Contains(lane))System.Threading.Interlocked.Exchange(ref _laneRevives[lane-100000610u],0);
    }
    internal void NoteThroneRevive(uint lane){
        if(Phase2Throne.Contains(lane))System.Threading.Interlocked.Increment(ref _laneRevives[lane-100000610u]);
    }
    internal uint RemainingThroneRevives(uint lane)=>
        (uint)Math.Max(0,4-System.Threading.Volatile.Read(ref _laneRevives[lane-100000610u]));
    // ozma.etc phase 2. Damage symbols are per visit. Once the last squad
    // leaves, commit the shared HP once and start timer 11 (1% every 5 s).
    private int _visitHp=10000,_occupancy,_pattern;
    private bool _shield,_releasedAtTick,_started;
    private DateTimeOffset _healDue,_patternDue;
    private readonly Dictionary<int,DateTimeOffset> _retry=new();
    internal void RetreatMember(int id,DateTimeOffset now){
        lock(_throneDamage)_retry[id]=now.AddSeconds(60);
    }
    internal int RetrySeconds(int id,DateTimeOffset now){
        lock(_throneDamage)return _retry.TryGetValue(id,out var due)?Math.Max(0,(int)Math.Ceiling((due-now).TotalSeconds)):0;
    }
    internal int ActivePattern { get {lock(_throneDamage)return _pattern;} }
    internal bool UpdateThrone(int? occupancy,DateTimeOffset now)
    {
        if(Phase!=2 || InBreak || Failed || Finished)return false;
        lock(_throneDamage){
            bool changed=false;
            if(_occupancy==0 && _healDue!=default && now>=_healDue){
                int ticks=1+(int)(now-_healDue).TotalSeconds/5;
                _visitHp=_throneHp=Math.Min(10000,_throneHp+100*ticks);
                _healDue=_throneHp==10000?default:_healDue.AddSeconds(5*ticks);
                changed=true;
            }
            if(occupancy is int count && _occupancy!=count){
                if(_occupancy==0){
                    _started=true;
                    Unlocked.Add(100000609u);
                    _healDue=default;
                    _patternDue=now.AddSeconds(60);
                }
                if(count==0){
                    _visitHp=_throneHp;
                    Array.Clear(_throneDamage);
                    _patternDue=default;
                    _pattern=0;
                    _healDue=_throneHp is >0 and <10000?now.AddSeconds(5):default;
                }
                _occupancy=count;
                changed=true;
            }
            if(ThroneReleased && !_releasedAtTick){
                _releasedAtTick=true;
                _shield=false;
                _pattern=0;
                if(_occupancy>0)_patternDue=now.AddSeconds(60);
                changed=true;
            }
            if(_occupancy==0 || _patternDue==default || now<_patternDue)return changed;
            if(_pattern!=0){
                _pattern=0;
                _patternDue=now.AddSeconds(ThroneReleased?90:60);
                return true;
            }
            _pattern=ThroneReleased ? _throneHp switch {
                >4000 and <=6000=>248, >2000 and <=4000=>249, >500 and <=2000=>255, _=>0
            } : _throneHp>8000?246:247;
            int seconds=_pattern switch {246=>40,247=>34,248=>45,249=>35,255=>30,_=>90};
            _patternDue=now.AddSeconds(seconds);
            return _pattern!=0;
        }
    }
    internal int ThroneHp { get { lock (_throneDamage) return _throneHp; } }
    internal bool ThroneReleased => Cleared.Contains(100000608u);
    internal bool ThroneLocked { get { lock(_throneDamage)return !ThroneReleased && _shield; } }

    internal bool RecordThroneDamage(uint lane, uint raw, byte op)
    {
        if (Phase!=2 || InBreak || Failed || Finished || !Phase2Throne.Contains(lane) ||
            !Unlocked.Contains(lane) || op>2 || raw>10000) return false;
        lock (_throneDamage)
        {
            int index=(int)(lane-100000610u);
            int before=_throneDamage[index];
            // A capped hit must not prevent this lane from dealing incremental
            // damage after the shield drops. Never carry excess into phase two.
            int next=op==1 ? (int)Math.Min(int.MaxValue,(long)before+raw) : Math.Max(before,(int)raw);
            if(next==before)return false;
            _throneDamage[index]=next;
            _throneHp=Math.Max(ThroneReleased ? 0 : 5000,_throneHp-(next-before));
            if(_throneHp<=5000 && !ThroneReleased)_shield=true;
            if(_throneHp<=7000 && !ThroneReleased)Unlocked.Add(100000608u);
            return true;
        }
    }
    internal void CompleteThrone(){
        lock(_throneDamage)_throneHp=0;
    }

    internal void ProjectThrone(AntonRaid state, int occupied)
    {
        lock(_throneDamage)
        {
            var v=state.Symbols;
            v[105]=1; v[106]=1;
            // 216 lets players move from the outer throne room into the boss room.
            // A completed encounter must not reopen the gate during settlement.
            v[216]=!Finished && !Failed && !InBreak && _throneHp>0 && _pattern==0 ? 1 : 0;
            v[227]=_healDue==default?0:1;
            for(int i=0;i<Phase2Dungeons.Length;i++)v[67+i]=Cleared.Contains(Phase2Dungeons[i])?1:0;
            v[228]=Cleared.Contains(100000609u)?1:0;
            v[229]=occupied; v[230]=_started?1:0;
            for(int i=0;i<3;i++)v[234+i]=_throneDamage[i];
            v[237]=Finished?0:_visitHp; v[238]=Finished?1:0; v[239]=1;
            v[240]=ThroneReleased?1:0; v[242]=ThroneLocked?1:0;
            v[302]=_throneHp; v[303]=_visitHp;
            v[300]=_pattern;
            v[304]=_pattern switch {246=>22,247=>23,248=>24,249=>25,255=>26,_=>0};
            foreach(int pattern in new[]{246,247,248,249,255})v[pattern]=_pattern==pattern?1:0;
            if(_pattern==249)v[249]=Array.FindIndex(new[]{231,232,233},k=>v.GetValueOrDefault(k)==1)+1;
            if(_pattern==255)v[256]=30+5*ChaosLevel;
        }
    }
}
public sealed partial class GameServer
{
    private async Task PollOzmaThroneAsync(GameSession s){
        if(s.Ozma is not {Phase:2,InBreak:false,Failed:false,Finished:false} z || !z.Link.Team || !CurrentPlayer(s))return;
        var now=DateTimeOffset.UtcNow;
        if(z.Remaining(now)<=0 || !z.UpdateThrone(null,now))return;
        _log.Write($"DIAG ozma-timer hp={z.ThroneHp} pattern={z.ActivePattern} released={z.ThroneReleased}");
        foreach(var peer in LinkedPlayers(s))await SendOzmaStatusAsync(peer,z);
    }

    private static bool CanTransferOzma(GameSession s,uint id)=>
        id is 100000608u or 100000609u && s.Ozma is {Phase:2,InBreak:false,Failed:false,Finished:false} z &&
        z.Link.Team && z.Unlocked.Contains(id) && !z.Cleared.Contains(id) &&
        s.Phase=="Dungeon" && OzmaRun.Phase2Throne.Contains(s.DungeonId) &&
        s.SpecialPeerReadyMap==s.MapId && SpecialDungeons.Find(s.DungeonId)?.Boss==s.MapId &&
        !s.PlayerDead && !s.SettlementStarted && !InOzmaPersonalRoom(s);

    private async Task SendOzmaStatusAsync(GameSession viewer,OzmaRun z)
    {
        if (!z.Link.Team || viewer.Stream==null || viewer.Ozma!=z || z.InBreak || z.Failed) return;
        var state=new AntonRaid();
        var v=state.Symbols;
        v[201]=z.ChaosLevel;
        if (z.Phase==1) v[107]=1;
        else {
            var active=LinkedPlayers(viewer).Where(p=>p.Phase=="Dungeon" && !p.SettlementStarted &&
                OzmaRun.Phase2Throne.Contains(p.DungeonId) && p.SpecialPeerReadyMap==p.MapId).Select(p=>p.MapId).ToHashSet();
            int count=0;
            for (int i=0;i<3;i++) {
                int here=active.Contains(100002924u+2u*(uint)i)?1:0;
                v[231+i]=here; count+=here;
            }
            bool opened=!z.Unlocked.Contains(100000609u);
            z.UpdateThrone(count,DateTimeOffset.UtcNow);
            if(opened && z.Unlocked.Contains(100000609u))
                foreach(var peer in LinkedPlayers(viewer))await SendOzmaDoorAsync(peer,z,100000609u);
            z.ProjectThrone(state,count);
        }
        await SendToSessionAsync(viewer,0,570,AntonPackets.Symbols(state),
            $"ozma-status570 viewer={viewer.Selected.Id} phase={z.Phase} hp={v.GetValueOrDefault(302)} base={v.GetValueOrDefault(237)} pattern={v.GetValueOrDefault(300)} count={v.GetValueOrDefault(229)} locked={v.GetValueOrDefault(242)} released={v.GetValueOrDefault(240)}");
        if(z.Phase==2 && viewer.RaidClockPhase==1)await SyncRaidMarksAsync(viewer,z);
    }

    // Under the per-viewer raid mark lock. A town departure (N6) is not a logout.
    private async Task SendOzmaMembersAsync(GameSession viewer, OzmaRun z, bool refresh)
    {
        var online=LinkedPlayers(viewer).Where(p=>BattleMember(p,z,viewer.GamePort))
            .Select(p=>p.Selected.Id).ToHashSet();
        var w=new List<byte>();
        Wire.PutU32(w,checked((uint)z.Link.Seats.Count));
        foreach(var id in z.Link.Seats.Keys.Order()){
            Wire.PutU16(w,(ushort)id);
            w.Add(online.Contains(id)?(byte)0:(byte)1);
        }
        byte[] body=w.ToArray();
        if(!refresh && body.AsSpan().SequenceEqual(viewer.OzmaMembersPacket))return;
        await SendToSessionAsync(viewer,0,752,body,
            $"ozma-members752 viewer={viewer.Selected.Id} connected={online.Count} total={z.Link.Seats.Count}");
        viewer.OzmaMembersPacket=body;
    }

    // Publish the same complete squad visits as N571, including DungeonSelect.
    // A fresh snapshot replaces the old one. No partial rows while C37s arrive.
    private async Task SendOzmaBattleRowsAsync(GameSession viewer, OzmaRun z,
        IReadOnlyDictionary<int,uint> visits, bool refresh)
    {
        var rows=DisplayRoster(viewer).Where(a=>visits.ContainsKey(a.Row.Id))
            .GroupBy(a=>(a.Squad,Room:visits[a.Row.Id])).OrderBy(g=>g.Key.Squad).ThenBy(g=>g.Key.Room).ToArray();
        var w=new List<byte>{checked((byte)rows.Length)};
        var log=new List<string>();
        int hp=z.ThroneHp;
        foreach(var group in rows){
            var d=group.Key.Room;
            bool throne=OzmaRun.Phase2Throne.Contains(d);
            uint pct=throne?(uint)((hp+99)/100):100u;
            var actors=group.OrderBy(a=>a.Position).Select(a=>a.Row.Id).ToArray();
            Wire.PutU16(w,group.Key.Squad);
            w.Add(checked((byte)actors.Length));
            foreach(var id in actors)Wire.PutU16(w,(ushort)id);
            Wire.PutU32(w,throne?z.RemainingThroneRevives(d):4u);
            Wire.PutU32(w,pct);
            w.Add(1);
            Wire.PutU32(w,pct);
            log.Add($"{group.Key.Squad}@{d}({string.Join(",",actors)})={pct}%");
        }
        byte[] body=w.ToArray();
        if(!refresh && body.AsSpan().SequenceEqual(viewer.OzmaBattlePacket))return;
        await SendToSessionAsync(viewer,0,621,body,
            $"ozma-battle621 viewer={viewer.Selected.Id} phase={z.Phase} squads={rows.Length} rows={string.Join(";",log)}");
        viewer.OzmaBattlePacket=body;
    }

    private async Task SendOzmaDoorAsync(GameSession viewer,OzmaRun run,uint id)
    {
        byte state=run.Cleared.Contains(id)?(byte)3:run.Unlocked.Contains(id)?(byte)0:(byte)2;
        await SendToSessionAsync(viewer,0,573,[..BitConverter.GetBytes(id),0,state],
            $"ozma-door573 viewer={viewer.Selected.Id} dungeon={id} state={state}");
    }

    private async Task RefreshThroneAfterDamageAsync(GameSession s,OzmaRun run,bool wasOpen)
    {
        await RefreshRaidClocksAsync(s,DateTimeOffset.UtcNow);
        if(!wasOpen && run.Unlocked.Contains(100000608u))
            foreach(var peer in LinkedPlayers(s))await SendOzmaDoorAsync(peer,run,100000608u);
    }

    private async Task RestoreOzmaTownMapAsync(GameSession s)
    {
        if (s.Phase!="Town" || s.Ozma is not {Phase:2,Failed:false,Finished:false,InBreak:false} z ||
            !z.Link.Team || s.RaidDraw!=null || s.SpecialRunPartyId!=s.PartyId || s.PartyId==0 ||
            !ReferenceEquals(ModernRun(s),z))return;
        await SendLinkedMapsAsync(s,z);
        await SyncRaidMarksAsync(s,z,replay:true);
        await SendOzmaDoorAsync(s,z,100000608u);
        foreach(uint id in OzmaRun.Phase2Throne)await SendOzmaDoorAsync(s,z,id);
        var now=DateTimeOffset.UtcNow;
        _log.Write($"DIAG ozma-town-ready char={s.Selected.Id} hp={z.ThroneHp} released={z.ThroneReleased} sanityOk={z.CheckThrone(100000610u,s.Selected.Id,now)} retrySec={z.RetrySeconds(s.Selected.Id,now)} seats={s.RaidMarks.Count}");
    }

    private async Task<bool> RouteOzmaThroneAsync(GameSession s,OzmaRun run,ushort op,byte[] body)
    {
        if (!run.Link.Team || op is not (39 or 654))return false;
        // C45 has switched the server room but the reporting client may
        // still be removing mobs from the previous one. Actor IDs are local.
        if(op==39 && s.Phase=="Dungeon" && s.MapId!=0 && s.SpecialPeerReadyMap!=s.MapId &&
            OzmaRun.IsOzmaDungeon(s.DungeonId) && !InOzmaPersonalRoom(s)){
            _log.Write($"DIAG ozma-stale39 char={s.Selected.Id} dungeon={s.DungeonId} map={s.MapId} ready={s.SpecialPeerReadyMap} bytes={body.Length}");
            return true;
        }
        bool damage=op==654 && body.Length>=4 && BitConverter.ToUInt32(body,0) is >=234 and <=236;
        if(op==654 && !damage)return false;
        bool ready=run.Phase==2 && !run.InBreak && !run.Failed && !run.Finished && !s.SettlementStarted &&
            s.Phase=="Dungeon" && OzmaRun.Phase2Throne.Contains(s.DungeonId) &&
            SpecialDungeons.Find(s.DungeonId)?.Boss==s.MapId && s.SpecialPeerReadyMap==s.MapId &&
            !InOzmaPersonalRoom(s) && BattleMember(s,run,s.GamePort) && run.Remaining(DateTimeOffset.UtcNow)>0;
        bool wasOpen=run.Unlocked.Contains(100000608u);
        if(damage){
            bool valid=ready && body.Length==9 && !s.PlayerDead && body[8]<=2 &&
                BitConverter.ToUInt32(body,0)==234u+(s.DungeonId-100000610u) && BitConverter.ToUInt32(body,4)<=10000;
            await SendToSessionAsync(s,1,654,valid?Packets.Ack():Packets.Fail(20),"ozma-throne-damage654");
            if(valid && run.RecordThroneDamage(s.DungeonId,BitConverter.ToUInt32(body,4),body[8]))
                await RefreshThroneAfterDamageAsync(s,run,wasOpen);
            return true;
        }
        if(!OzmaRun.Phase2Throne.Contains(s.DungeonId) ||
            SpecialDungeons.Find(s.DungeonId)?.Boss!=s.MapId || body.Length<4)return false;
        var actor=BitConverter.ToUInt32(body,0);
        bool boss=Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item1==actor && m.Item4==3);
        if(!boss && !OzmaParentRoomClearing(s,body))return false;
        // The transition may despawn the phase-one actor together with the orbs.
        // 0xffff names no killer. This is not a raid victory with HP remaining.
        if(boss && body.Length>=6 && BitConverter.ToUInt16(body,4)==ushort.MaxValue && run.ThroneHp>0){
            _log.Write($"DIAG ozma-uncredited39 char={s.Selected.Id} actor={actor} hp={run.ThroneHp} released={run.ThroneReleased}");
            return true;
        }
        if(run.ThroneReleased)return false;
        // A lethal report before Astaros can only reach the floor. Do not credit
        // an actor, send N38, mark this lane cleared or grant a stage reward.
        if(ready && !run.ThroneLocked){
            run.RecordThroneDamage(s.DungeonId,(uint)(run.ThroneHp-5000),1);
            await RefreshThroneAfterDamageAsync(s,run,wasOpen);
        }
        return true;
    }
}


public sealed partial class GameSession
{
    internal byte[]? OzmaBattlePacket, OzmaMembersPacket;
}
