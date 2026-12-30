using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

// 100CN V34 etc/raid/fiendwar_kr/fiendwar.etc, multiplayer PHASE only.
// Keys are AREA INDEX values, not the numbers printed on the battlefield.
internal sealed class FiendWarField
{
    internal static readonly int[] Outposts = [19,21,23];
    internal static readonly int[] Centers = [27,28,29];
    internal static readonly int[][] Routes =
    [
        [24,20,14,9,10,6,3],    // 09 08 05 04 03 02 01
        [25,16,11,7,4],         // 16 14 13 12 11
        [26,22,18,13,12,8,5]    // 26 25 22 21 20 19 18
    ];
    internal static readonly int[] Fronts = [14,16,18];
    internal static readonly int[] NeutralAreas = [9,10,11,12,13,14,16,18,20,22,24,25,26];
    internal static uint Dungeon(int area) => area==31 ? 291100339u : 291100334u+(uint)area;
    internal static int Lane(int area) => Array.FindIndex(Routes, r=>Array.IndexOf(r,area)>=0);
    internal static int Delay(int area) => area is 7 or 11 or 16 ? 130 : 100;
    internal sealed class Unit(int kind,int seconds,int level=1)
    {
        internal readonly int Kind=kind;
        internal readonly int Level=level;
        internal int Total=seconds, Left=seconds;
    }
    private readonly CosmoFiendWarRun war;
    private readonly Random random;
    // The lane assignment belongs to this raid, including repair and recapture.
    private readonly byte[] outpostMaze=[0,1,2], centerMaze=[0,1,2];
    internal byte Maze(int area)
    {
        int lane=Array.IndexOf(Outposts,area);
        if(lane>=0)return outpostMaze[lane];
        lane=Array.IndexOf(Centers,area);
        if(lane>=0)return centerMaze[lane];
        if(Enemies.TryGetValue(area,out var unit))return checked((byte)(unit.Kind-1));
        if(Neutrals.TryGetValue(area,out int neutral))return checked((byte)(3+neutral));
        return 0;
    }

    // V34 navigation/enemy uses 1..4 for waves, 5/6 for radar/turret,
    // 7..9 for outposts, 10..12 for logistics bases, 13 for the Gate.
    internal Dictionary<int,int> Hostiles()
    {
        var rows=Enemies.ToDictionary(k=>k.Key,k=>k.Value.Kind);
        for(int i=0;i<3;i++)
        {
            if(!Cleared(Outposts[i]))rows.Add(Outposts[i],7+outpostMaze[i]);
            if(!Cleared(Centers[i]))rows.Add(Centers[i],10+centerMaze[i]);
        }
        return rows;
    }
    internal int UnitLevel(int area)=>Enemies.TryGetValue(area,out var unit)?unit.Level:1;
    private int seconds, neutralIn=1;
    internal readonly Dictionary<int,Unit> Enemies=new();
    internal readonly Dictionary<int,int> Neutrals=new();
    internal readonly HashSet<int> Busy=new();
    // A party may not hold an advancing unit or its source indefinitely.
    // V34 DUNGEON LIMIT TIME for the field, distinct from the raid deadline.
    private readonly Dictionary<int,int> battleEnds=new();
    internal void Engage(int area)
    {
        Busy.Add(area);
        if(area is <6 or >29)return;
        int limit=area switch{19 or 21 or 23=>240,27 or 28 or 29=>360,_=>210};
        battleEnds.TryAdd(area,seconds+limit);
    }
    internal void TrackOccupants(HashSet<int> areas)
    {
        foreach(int a in battleEnds.Keys.Where(a=>!areas.Contains(a)).ToArray())battleEnds.Remove(a);
        Busy.IntersectWith(areas);
        foreach(int a in areas)Engage(a);
    }
    internal IEnumerable<int> TimedOut()=>battleEnds.Where(kv=>kv.Value<=seconds).Select(kv=>kv.Key);
    internal readonly HashSet<int> Warnings=new();
    internal readonly HashSet<int> Overrun=new();
    internal readonly int[] Spawn=[300,300,300], Repair=new int[3];
    internal int Battery, LostAt;
    internal bool InWorlds;
    internal int Revision=1;
    internal int Published;
    internal long LastClock=-1;
    internal bool FailureSent;
    internal bool Radar=>Cleared(15);
    internal bool Cleared(int area)=>war.Cleared.Contains(Dungeon(area));
    internal int Source(int lane)=>!Cleared(Outposts[lane]) ? Outposts[lane] :
        Repair[lane]==0 ? Centers[lane] : 0;
    internal int Target(int lane)=>Source(lane)==Centers[lane] ? Routes[lane][0] : Fronts[lane];
    internal bool HasFight(int area)=>area is 15 or 17 or 19 or 21 or 23 or 27 or 28 or 29
        ? !Cleared(area) : Enemies.ContainsKey(area)||Neutrals.ContainsKey(area);
    internal FiendWarField(CosmoFiendWarRun run,Random? rng=null)
    {
        war=run;
        random=rng??Random.Shared;
        random.Shuffle(outpostMaze);
        random.Shuffle(centerMaze);
        foreach(int area in Fronts)Create(area);
    }
    private void Create(int area)
    {
        int draw=random.Next(100000);
        Put(area,draw<30000?1:draw<60000?2:draw<90000?3:4);
    }
    private void Put(int area,int kind,int level=1)
    {
        war.Cleared.Remove(Dungeon(area));
        Revision++;
        if(area is 3 or 4 or 5){
            LostAt=area;
            war.Failed=true;
            return;
        }
        // A wave catching an engaged squad interrupts its old fight.
        if(Busy.Contains(area))Overrun.Add(area);
        bool joined=Neutrals.ContainsKey(area);
        // The existing unit is reinforced when the next wave catches it.
        if(Enemies.TryGetValue(area,out var waiting)){
            kind=waiting.Kind;
            level+=waiting.Level;
        }
        Enemies[area]=new Unit(kind,Delay(area)+(joined?60:0),level);
    }
    private void Move(int area)
    {
        if(!Enemies.Remove(area,out var unit))return;
        Neutrals.Remove(area);
        int lane=Lane(area);
        int[] route=Routes[lane];
        int next=route[Array.IndexOf(route,area)+1];
        if(next==Fronts[lane] && war.Cleared.Remove(Dungeon(Outposts[lane])))
            Spawn[lane]=300; // enemy passes the outpost and takes it back
        Put(next,unit.Kind,unit.Level);
    }
    private void Warn(int area)
    {
        if(area is 3 or 4 or 5)Warnings.UnionWith([2,3,4,5]);
        else Warnings.Add(area);
        Revision++;
    }
    private void Reinforce(int lane)
    {
        Create(Target(lane));
        Spawn[lane]=300;
    }
    private void FillNeutrals()
    {
        var choices=NeutralAreas.Where(a=>!Busy.Contains(a) && !Neutrals.ContainsKey(a)
            && !Enemies.ContainsKey(a)).ToArray();
        random.Shuffle(choices);
        foreach(int a in choices.Take(Math.Max(0,3-Neutrals.Count))){
            war.Cleared.Remove(Dungeon(a));
            // N1514 has two visible neutral portraits in V34. Slot 3 is empty.
            Neutrals[a]=random.Next(1,3);
            Revision++;
        }
    }
    internal void Won(int a)
    {
        battleEnds.Remove(a);
        Busy.Remove(a);
        Enemies.Remove(a);
        Neutrals.Remove(a);
        Revision++;
        if(a==17)Battery=60;
        int lane=Array.IndexOf(Outposts,a);
        if(lane>=0)Spawn[lane]=300;
        lane=Array.IndexOf(Centers,a);
        if(lane>=0)Repair[lane]=720;
    }
    internal void GiveUp(int area)
    {
        battleEnds.Remove(area);
        if(!Busy.Remove(area)||InWorlds||war.Failed||war.Finished)return;
        Revision++;
        if(Overrun.Remove(area))return;
        if(Enemies.ContainsKey(area)){Move(area);return;}
        for(int i=0;i<3;i++)if(Source(i)==area){Reinforce(i);return;}
    }
    internal void SetWorlds(bool both)
    {
        if(both==InWorlds)return;
        InWorlds=both;
        if(both){
            Enemies.Clear();
            Warnings.Clear();
        }
        Revision++;
    }
    // Elapsed wall seconds are consumed once per raid, never per member. Keeping
    // the fractional part anchored to StartedAt avoids drift on quiet sockets.
    internal void Advance(DateTimeOffset now)
    {
        if(war.Finished||war.Failed)return;
        int end=(int)Math.Clamp((now-war.StartedAt).TotalSeconds,0,CosmoFiendWarRun.TotalSeconds);
        while(seconds<end && !war.Failed){
            seconds++;
            bool frozen=Battery>0;
            if(Battery>0 && --Battery==0)Revision++;
            if(InWorlds)continue;
            if(Neutrals.Count<3 && --neutralIn<=0){
                FillNeutrals();
                neutralIn=90;
            }
            // Process existing units before spawns so a new unit always has its
            // full first interval. A battle only pauses the node being fought.
            if(!frozen){
                foreach(var (area,unit) in Enemies.OrderBy(k=>k.Key).ToArray()){
                    if(Busy.Contains(area)||Enemies.GetValueOrDefault(area)!=unit)continue;
                    if(--unit.Left==5){
                        int lane=Lane(area);
                        var route=Routes[lane];
                        int next=route[Array.IndexOf(route,area)+1];
                        Warn(next);
                        if(next==Fronts[lane])Warn(Outposts[lane]);
                    }
                    if(unit.Left<=0)Move(area);
                    if(war.Failed)return;
                }
                for(int lane=0;lane<3;lane++){
                    int from=Source(lane);
                    if(from==0||Busy.Contains(from))continue;
                    if(--Spawn[lane]==5)Warn(Target(lane));
                    if(Spawn[lane]<=0)Reinforce(lane);
                }
            }
            for(int lane=0;lane<3;lane++){
                if(Repair[lane]<=0 || --Repair[lane]!=0)continue;
                war.Cleared.Remove(Dungeon(Centers[lane]));
                Spawn[lane]=300;
                Create(Routes[lane][0]);
            }
        }
    }
}
