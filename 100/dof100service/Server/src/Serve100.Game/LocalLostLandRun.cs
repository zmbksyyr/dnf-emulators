using System.Collections.Immutable;

namespace Serve100.Game;

public readonly record struct LocalLostLandVisit(Guid RunId,int Generation,uint Map);
public readonly record struct LocalLostLandTime(long ElapsedMs)
{
    public const long Duration=1_800_000;
    public long Period=>ElapsedMs/120_000;
    public bool Night=>!Expired&&Period%2==1;
    public bool Expired=>ElapsedMs>=Duration;
    public int MinutesLeft=>Expired?0:(int)((Duration-ElapsedMs+59_999)/60_000);
}

// An open-world visit is not an ordinary room-clear. Commands are planned
// immutably so abandoning a write cannot advance a gate or a kill.
public sealed partial record LocalLostLandRun : IModuleState
{
    public const uint Dungeon=4000,Start=11200,Doctor=11250;
    private readonly TimeProvider clock;
    private readonly Guid owner;
    private readonly long epoch;
    private readonly ushort character;
    private readonly ImmutableDictionary<(byte X,byte Y),LocalLostLandMap.Cell> places;
    private LocalLostLandMap.Cell here;
    private long? Started {get;init;}
    private long? LoadedAt {get;init;}
    private ImmutableHashSet<ushort> Dead {get;init;}=[];
    public ImmutableHashSet<uint> Captains {get;private init;}=[];
    public LocalLostLandVisit Visit {get;private init;}
    public uint Tower {get;}
    public uint? TowerFrom {get;private init;}
    public bool GuardsUnlocked=>Captains.Contains(69646)&&(Captains.Contains(69584)||Captains.Contains(69591))
        &&Captains.Contains(69625)&&Captains.Contains(69660)&&Captains.Contains(69619);
    public LocalDungeonRoom Room=>here.Room;
    public ushort ActorFirst=>here.First;
    public IEnumerable<LocalDungeonRoom> Rooms=>places.Values.Select(cell=>cell.Room);
    public LocalLostLandTime Time=>new(Started is {} start?(long)clock.GetElapsedTime(start).TotalMilliseconds:0);
    public bool Loaded=>LoadedAt.HasValue;
    public bool Current(LocalAccountSnapshot account)=>account.OwnerGuid==owner&&account.Epoch==epoch
        &&account.Selected?.Id==character&&account.Phase==LocalEntryPhase.TownReady;

    internal LocalLostLandRun(LocalAccountSnapshot account,Guid runId,uint tower,TimeProvider clock)
    {
        this.clock=clock;owner=account.OwnerGuid;epoch=account.Epoch;character=account.Selected!.Id;
        Tower=tower;
        byte level=Math.Clamp(account.Selected.Level,(byte)1,(byte)100);
        places=LocalLostLandMap.Cells.Where(cell=>cell.Room.MapId is not (>=11247 and <=11249)||cell.Room.MapId==tower)
            .Select(cell=>cell with {Room=cell.Room with
            {
                Monsters=cell.Room.Monsters.Select(m=>m.Level==0?m with {Level=level}:m).ToImmutableArray()
            }}).ToImmutableDictionary(cell=>(cell.Room.X,cell.Room.Y));
        here=places.Values.Single(cell=>cell.Room.MapId==Start);
        Visit=new(runId,1,Start);
    }

    private LocalLostLandTime Require(LocalAccountSnapshot account,LocalLostLandVisit visit,bool loading=false)
    {
        if(!Current(account)||visit!=Visit)throw new LocalEntryLeaseException();
        var now=Time;
        if(now.Expired||!loading&&(!Loaded||account.Selected!.Gameplay.Progression.Hp==0))
            throw new InvalidDataException("Lost Land requires an active, loaded visit");
        return now;
    }

    public LocalLostLandRun Load(LocalAccountSnapshot account,LocalLostLandVisit visit)
    {
        var now=Require(account,visit,true);
        return Loaded?this:this with {Started=Started??clock.GetTimestamp(),LoadedAt=now.ElapsedMs};
    }

    public ImmutableDictionary<ushort,LocalDungeonMonster> Living
    {
        get
        {
            var actors=Reinforcements.ToBuilder();
            for(int i=0;i<Room.Monsters.Length;i++)
            {
                ushort id=checked((ushort)(ActorFirst+i));
                if(!Dead.Contains(id))actors.Add(id,Room.Monsters[i]);
            }
            return actors.ToImmutable();
        }
    }

    // The caller has already established the death source. Passive objects
    // and the hunter's departure do not authorize a monster kill.
    public LocalLostLandRun Defeat(LocalAccountSnapshot account,LocalLostLandVisit visit,ushort actor)
    {
        Require(account,visit);
        if(!Living.TryGetValue(actor,out var monster))
            throw new InvalidDataException("Lost Land actor is absent or already defeated");
        uint code=monster.Code;
        bool guard=code is >=69700 and <=69704 or 69708;
        if(guard&&(!GuardsUnlocked||TowerFrom.HasValue))
            throw new InvalidDataException("Lost Land guard cannot open the tower");
        return this with
        {
            Dead=Dead.Add(actor),Reinforcements=Reinforcements.Remove(actor),
            Captains=code is 69646 or 69584 or 69591 or 69625 or 69660 or 69619?Captains.Add(code):Captains,
            TowerFrom=guard?Room.MapId:TowerFrom
        };
    }

    private bool Connects(LocalDungeonRoom next)
    {
        if(Room.MapId==next.MapId)return false;
        bool transfer=here.Transfers.Contains((next.X,next.Y));
        if(next.MapId==Tower)return transfer&&TowerFrom==Room.MapId;
        if(Room.MapId==Tower)return transfer&&TowerFrom==next.MapId;
        if(transfer)return true;
        var (outgoing,incoming)=(next.X-Room.X,next.Y-Room.Y) switch
        {
            (1,0)=>(1,4),(-1,0)=>(4,1),(0,1)=>(8,2),(0,-1)=>(2,8),_=>(0,0)
        };
        return (Room.Gates&outgoing)!=0&&(next.Gates&incoming)!=0;
    }

    public IEnumerable<LocalDungeonRoom> Exits=>Rooms.Where(Connects);

    public LocalLostLandRun Move(LocalAccountSnapshot account,LocalLostLandVisit visit,LocalDungeonMoveCommand command)
    {
        Require(account,visit);
        if(command.ExpectedRoom is {} expected&&expected!=(Visit.RunId,Room.MapId,Room.X,Room.Y))
            throw new LocalEntryLeaseException();
        if(!places.TryGetValue((command.X,command.Y),out var next)||!Connects(next.Room))
            throw new InvalidDataException("Lost Land destination has no available door or transfer");
        return Enter(next);
    }

    private LocalLostLandRun Enter(LocalLostLandMap.Cell next)
    {
        return this with
        {
            here=next,Visit=new(Visit.RunId,checked(Visit.Generation+1),next.Room.MapId),LoadedAt=null,
            Reinforcements=ImmutableDictionary<ushort,LocalDungeonMonster>.Empty,
            Schedules=ImmutableDictionary<uint,ImmutableArray<long>>.Empty,Hunter=null
        };
    }
}
