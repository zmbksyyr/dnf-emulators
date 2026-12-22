using System.Collections.Immutable;

namespace Serve100.Game;

// Keep the opaque field as part of request identity; a token alone is
// insufficient to replay a grouped C520.
public sealed record LocalLostLandSpawn(uint Monster,uint Token,uint Source,uint Field14,byte Count);
public sealed record LocalLostLandWave(LocalLostLandSpawn Request,ushort First,byte Level,int Generation,long Period);

public sealed partial record LocalLostLandRun
{
    private const uint Chaser=59822;
    private ImmutableDictionary<uint,LocalLostLandWave> Waves {get;init;}=ImmutableDictionary<uint,LocalLostLandWave>.Empty;
    private ImmutableDictionary<uint,ImmutableArray<long>> Schedules {get;init;}=ImmutableDictionary<uint,ImmutableArray<long>>.Empty;
    private ImmutableDictionary<ushort,LocalDungeonMonster> Reinforcements {get;init;}=ImmutableDictionary<ushort,LocalDungeonMonster>.Empty;
    private int Summoned {get;init;}
    private LocalLostLandWave? Hunter {get;init;}
    private bool Hunting(LocalLostLandTime now)=>now.Night&&Hunter?.Period==now.Period;
    public ushort? ActiveHunter=>Hunting(Time)?Hunter!.First:null;
    private static bool HunterArea(uint map)=>map is 11200 or 11202 or 11203 or 11204 or 11251
        or >=11220 and <=11228 or 38000 or 38001 or 38003 or 38004 or >=38006 and <=38008
        or >=38011 and <=38019 or >=38030 and <=38044 or >=38051 and <=38053
        or >=38055 and <=38057 or >=38059 and <=38061;

    public LocalLostLandRun RemoveHunter(LocalAccountSnapshot account,LocalLostLandVisit visit,ushort actor)
    {
        var now=Require(account,visit);
        if(!Hunting(now)||Hunter!.First!=actor)throw new InvalidDataException("Lost Land hunter is absent");
        return this with {Hunter=null};
    }

    public (LocalLostLandRun Run,LocalLostLandWave Wave) Summon(LocalAccountSnapshot account,
        LocalLostLandVisit visit,LocalLostLandSpawn request)
    {
        var now=Require(account,visit);
        bool hunter=request.Monster==Chaser;
        if(Waves.TryGetValue(request.Token,out var previous))
        {
            bool active=hunter?Hunting(now)&&previous==Hunter:
                !Enumerable.Range(previous.First,previous.Request.Count).Any(id=>Dead.Contains((ushort)id));
            if(previous.Generation!=Visit.Generation||request!=previous.Request||!active)
                throw new InvalidDataException("Lost Land summon token is stale or changed");
            return (this,previous);
        }
        if(request.Count==0||Summoned+request.Count>3000)
            throw new InvalidDataException("Lost Land summon count outside the run allocation");
        var wave=new LocalLostLandWave(request,checked((ushort)(8000+Summoned)),hunter?(byte)85:(byte)20,Visit.Generation,now.Period);
        var next=this with {Waves=Waves.Add(request.Token,wave),Summoned=Summoned+request.Count};
        if(hunter)
        {
            if(request.Source!=37246||request.Count!=1||!HunterArea(Room.MapId)||!now.Night||Hunting(now))
                throw new InvalidDataException("Lost Land hunter requires a new night summon in an eligible room");
            return (next with {Hunter=wave},wave);
        }

        if(!LocalLostLandMap.Points.TryGetValue((Room.MapId,request.Source),out byte points)||request.Count>points
            ||!LocalLostLandMap.Rules.TryGetValue(request.Source,out var rule)||rule.Monster!=request.Monster
            ||rule.NightOnly&&!now.Night||Living.Values.Count(m=>m.Code==rule.Monster)>rule.MaxBefore)
            throw new InvalidDataException("Lost Land placement cannot summon this group");

        // Each placement of an object has its own timer. Accept one native
        // loading frame of lead without advancing any subsequent deadline.
        long[] due=Schedules.TryGetValue(request.Source,out var saved)?saved.ToArray():
            Enumerable.Repeat(LoadedAt!.Value+rule.DelayMs,points).ToArray();
        Array.Sort(due);
        if(due[request.Count-1]>now.ElapsedMs+250)throw new InvalidDataException("Lost Land spawn is not due");
        var actors=Reinforcements.ToBuilder();
        for(int i=0;i<request.Count;i++)
        {
            due[i]=Math.Max(now.ElapsedMs,due[i])+rule.DelayMs;
            actors.Add(checked((ushort)(wave.First+i)),new(request.Monster,wave.Level,0,false));
        }
        return (next with
        {
            Schedules=Schedules.SetItem(request.Source,due.ToImmutableArray()),
            Reinforcements=actors.ToImmutable()
        },wave);
    }
}
