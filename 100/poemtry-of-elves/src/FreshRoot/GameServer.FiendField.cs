using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed class FiendFieldView
{
    internal Guid Instance;
    internal readonly Dictionary<int,int> Flags=new(), Monsters=new(), Enemies=new();
    internal readonly Dictionary<int,int> EnemyLevels=new();
    internal readonly Dictionary<(int area,int type),(int total,int left)> Clocks=new();
    internal bool Open, Initialized;
}

public sealed partial class GameSession
{
    internal FiendFieldView FieldView=new();
}

public sealed partial class GameServer
{
    // Called under the same command gate as dungeon dispatch and idle socket timers.
    private async Task TickFiendFieldAsync(GameSession s,CosmoFiendWarRun war,DateTimeOffset now)
    {
        var f=war.Field!;
        if(f.FailureSent || war.Finished || !CurrentPlayer(s))return;
        war.Tick(now);
        long at=(now-war.StartedAt).Ticks/TimeSpan.TicksPerSecond;
        if(!war.Failed && f.Published==f.Revision && f.LastClock==at)return;
        f.LastClock=at;
        var live=LinkedPlayers(s);
        var occupied=live.Where(p=>Visiting(p)&&!p.SettlementStarted&&CosmoFiendWarRun.IsRaidMap(p.DungeonId))
            .Select(p=>(int)CosmoFiendWarRun.RaidArea(p.DungeonId)).ToHashSet();
        f.TrackOccupants(occupied);
        if(!war.Failed){
            foreach(int area in f.Overrun.Union(f.TimedOut()).ToArray()){
                var leader=live.FirstOrDefault(p=>p.DungeonId==FiendWarField.Dungeon(area)&&
                    p.Phase=="Dungeon" && !p.SettlementStarted && SpecialMembers(p).FirstOrDefault()==p);
                if(leader!=null){
                    string cause=f.Overrun.Contains(area)?"intercept":"timeout";
                    _log.Write($"DIAG fiendwar-{cause} area={area} party={leader.PartyId}");
                    await RetreatSpecialPartyAsync(leader.Stream,leader,"fiendwar",new byte[]{1,2,1});
                    if(war.Failed)break;
                }
                if(!occupied.Contains(area))f.Overrun.Remove(area);
            }
        }
        if(war.Failed){
            _log.Write($"DIAG fiendwar-lost raid={war.Id} entry={f.LostAt} elapsed={at}");
            await RefreshRaidClocksAsync(s,now);
            f.FailureSent=true;
            return;
        }
        bool changed=f.Published!=f.Revision;
        if(changed){
            _log.Write($"DIAG fiendwar-field raid={war.Id} elapsed={at} radar={f.Radar} battery={f.Battery} outposts={string.Join(",",FiendWarField.Outposts.Select(a=>f.Cleared(a)?0:1))} revive={string.Join(",",f.Repair)} enemies={string.Join(",",f.Enemies.Select(x=>$"{x.Key}:{x.Value.Left}"))} warnings={string.Join(",",f.Warnings)}");
        }
        foreach(var p in live){
            if(p.FiendWarPhase!=2)continue;
            await p.RaidMarkLock.WaitAsync();
            try{
                if(!ReferenceEquals(p.CosmoFiend,war) || p.FiendWarPhase!=2)continue;
                if(changed){
                    // A warning or a wave is not a player movement. Preserve
                    // N1513 road positions between actual entrance/exit events.
                    await SendLinkedMapsAsync(p,war);
                    await SendFiendWarProgressAsync(p,war,p.RaidMarks,false,syncPositions:false);
                }else await SendFiendFieldAsync(p,war,f,false);
            }finally{p.RaidMarkLock.Release();}
            if(f.Warnings.Count>0){
                var rows=new List<byte>{(byte)f.Warnings.Count};
                foreach(int a in f.Warnings){rows.Add((byte)a);rows.Add(0);}
                await SendToSessionAsync(p,0,1512,rows.ToArray(),"fiendwar-warning1512");
            }
        }
        f.Warnings.Clear();
        f.Published=f.Revision;
    }

    // A viewer joining late receives current rows, never the historical cutscenes.
    private async Task SendFiendFieldAsync(GameSession p,CosmoFiendWarRun war,FiendWarField f,bool replay)
    {
        var v=p.FieldView;
        if(v.Instance!=war.Link.Instance)
            p.FieldView=v=new FiendFieldView{Instance=war.Link.Instance};
        var symbols=new AntonRaid();
        void Flag(int key,int value,int on=0,int off=0){
            bool known=v.Flags.TryGetValue(key,out int old);
            // V34 announces every 83..85 write as a capture or repair, even
            // after an ordinary map transition. A fresh session has no flags.
            if(!known||old!=value)symbols.Symbols[key]=value;
            int movie=value==1?on:off;
            if(known && value!=old && movie!=0)symbols.Symbols[movie]=1;
            v.Flags[key]=value;
        }
        bool reveal=f.Radar && v.Flags.GetValueOrDefault(81)==0;
        Flag(81,f.Radar?1:0,121,122);
        Flag(82,f.Battery>0?1:0,123,124);
        for(int i=0;i<3;i++){
            Flag(83+i,f.Cleared(FiendWarField.Outposts[i])?0:1);
            Flag(89+i,!f.InWorlds && f.Source(i)!=0?1:0);
            Flag(98+i,f.Repair[i]>0?1:0);
        }
        if(!v.Open && war.BasesOpen && v.Initialized)symbols.Symbols[125]=1;
        v.Open=war.BasesOpen;
        v.Initialized=true;
        if(symbols.Symbols.Count>0)
            await SendToSessionAsync(p,0,1518,AntonPackets.Symbols(symbols),
                $"fiendwar-points1518 char={p.Selected.Id} flags={string.Join(",",symbols.Symbols.Select(x=>$"{x.Key}:{x.Value}"))}");

        async Task MarkUnits(bool marching,Dictionary<int,int> previous,Dictionary<int,int> current){
            var rows=new List<byte>{0};
            void Row(int area,int kind,uint operation){
                rows[0]++;
                rows.Add((byte)area);
                Wire.PutU32(rows,(uint)kind);
                // Slot 0 is the concealed '?' icon. The final N1515 integer
                // is the reinforcement level, independent of the portrait.
                rows.Add((byte)(f.Radar?kind:0));
                Wire.PutU32(rows,operation);
                if(marching)Wire.PutU32(rows,(uint)(operation==2
                    ? v.EnemyLevels.GetValueOrDefault(area,1) : f.UnitLevel(area)));
            }
            foreach(var (area,kind) in previous)
                if(current.GetValueOrDefault(area)!=kind)Row(area,kind,2);
            foreach(var (area,kind) in current)
                if(replay || reveal || previous.GetValueOrDefault(area)!=kind ||
                   (marching && v.EnemyLevels.GetValueOrDefault(area)!=f.UnitLevel(area)))Row(area,kind,1);
            if(rows[0]==0)return;
            ushort op=(ushort)(marching?1515:1514);
            await SendToSessionAsync(p,0,op,rows.ToArray(),$"fiendwar-units{op} char={p.Selected.Id} rows={rows[0]} revealed={f.Radar} kinds={string.Join(",",current.OrderBy(k=>k.Key).Select(k=>$"{k.Key}:{k.Value}"))}");
            previous.Clear();
            foreach(var pair in current)previous[pair.Key]=pair.Value;
            if(marching){
                v.EnemyLevels.Clear();
                foreach(int area in current.Keys)v.EnemyLevels[area]=f.UnitLevel(area);
            }
        }
        // An advancing unit supersedes the neutral encounter while they share a cell.
        await MarkUnits(false,v.Monsters,f.Neutrals.Where(k=>!f.Enemies.ContainsKey(k.Key)).ToDictionary());
        await MarkUnits(true,v.Enemies,f.Hostiles());

        var clocks=new Dictionary<(int area,int type),(int total,int left)>();
        foreach(var (a,u) in f.Enemies)clocks[(a,0)]=(u.Total,u.Left);
        if(!f.InWorlds){
            for(int i=0;i<3;i++){
                int source=f.Source(i);
                if(source!=0)clocks[(source,2+i)]=(300,f.Spawn[i]);
                if(f.Repair[i]>0)clocks[(FiendWarField.Centers[i],5+i)]=(720,f.Repair[i]);
            }
        }
        if(f.Battery>0)clocks[(17,8)]=(60,f.Battery);
        var timers=new List<byte>{0};
        void Timer(int area,int type,int total,int left){
            timers[0]++;
            timers.Add((byte)area);
            timers.Add((byte)type);
            Wire.PutU32(timers,(uint)total);
            Wire.PutU32(timers,(uint)left);
        }
        foreach(var (a,t) in v.Clocks.Keys)
            if(!clocks.ContainsKey((a,t)))Timer(a,t,0,0);
        foreach(var (key,time) in clocks)
            if(replay || v.Clocks.GetValueOrDefault(key)!=time)
                Timer(key.area,key.type,time.total,time.left);
        if(timers[0]>0){
            await SendToSessionAsync(p,0,1516,timers.ToArray(),"fiendwar-clocks1516");
            v.Clocks.Clear();
            foreach(var entry in clocks)v.Clocks[entry.Key]=entry.Value;
        }
    }
}
