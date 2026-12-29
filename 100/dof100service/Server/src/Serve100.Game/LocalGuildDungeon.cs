namespace Serve100.Game;

public sealed class LocalGuildDungeon
{
    // 0_2way6dungeon.etc. N731 uses integral clear counts. The activation
    // threshold is expressed in percent and each increment in hundredths.
    public static readonly (uint Id,int Increment,int Required,uint Contribution,uint[] Parents)[] Gates=
    [
        (8500,150,50,60,[]),(8504,75,50,80,[8500]),(8507,50,50,100,[8500]),
        (8505,50,50,100,[8504]),(8503,75,50,80,[8507]),(8508,30,100,150,[8503,8505])
    ];
    public Dictionary<uint,int> Wins {get;set;}=[];
    // 卷轴另存玩家库。每个有下游的门都必须有一次真实通关才能越过解锁阈值。
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyDictionary<uint,int> Scrolls {get;set;}=System.Collections.Immutable.ImmutableDictionary<uint,int>.Empty;
    public int Gauge(uint id,int extra=0)
    {
        var gate=Gates.Single(g=>g.Id==id);
        int wins=Wins.GetValueOrDefault(id);
        int limit=wins==0&&Gates.Any(g=>g.Parents.Contains(id))
            ?(100*gate.Required+gate.Increment-1)/gate.Increment-1:(10000+gate.Increment-1)/gate.Increment;
        return (int)Math.Clamp((long)wins+Scrolls.GetValueOrDefault(id)+extra,0,limit);
    }
    public long Month {get;set;}
    public uint MonthlyClears {get;set;}

    public bool Open(uint id)=>Gates.Any(g=>g.Id==id&&g.Parents.All(p=>
    {
        var gate=Gates.Single(row=>row.Id==p);
        return (long)Gauge(p)*gate.Increment>=100*gate.Required;
    }));
    public uint Clear(uint id,DateTimeOffset now)
    {
        if(!Open(id))throw new InvalidDataException("Guild dungeon prerequisite is not met");
        var gate=Gates.Single(g=>g.Id==id);
        Wins[id]=Math.Min((10000+gate.Increment-1)/gate.Increment,Wins.GetValueOrDefault(id)+1);
        long month=LocalCashPurchaseLimits.MonthStart(now);
        if(Month!=month){Month=month;MonthlyClears=0;}
        MonthlyClears=Math.Min(120u,MonthlyClears+1);
        return gate.Contribution;
    }

    public static bool Mechanism(LocalDungeonState run,LocalDungeonRoom room,uint code)=>run.Gate==37&&(
        run.Definition?.Id,room.MapId,code) is (8505,33952,74030) or (8507,33971,73000) or (8508,33982 or 33984,74090);
    public static bool Removed(LocalDungeonState run,LocalDungeonRoom room,uint monster)
    {
        uint key=(room.MapId,monster) switch {(33952,65716)=>74030u,(33971,71103)=>73000u,(33982 or 33984,70704)=>74090u,_=>0u};
        return key!=0&&Mechanism(run,room,key)&&run.DeadPassiveObjects.Contains((room.X,room.Y,key));
    }
    public static bool BothWards(LocalDungeonState run)=>run.Definition is {Id:8508} map
        &&new uint[]{33982,33984}.All(id=>map.Rooms.Any(room=>room.MapId==id&&run.ClearedRooms.Contains((room.X,room.Y))));
}
