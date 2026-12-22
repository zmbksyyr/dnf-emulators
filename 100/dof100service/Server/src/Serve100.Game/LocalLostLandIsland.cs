using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalLostLandGround(uint Key,ushort Slot,uint Item,uint Quantity,LocalLostLandVisit Visit);
public sealed record LocalLostLandWarp(LocalLostLandVisit Visit,uint Target,uint Item,ushort Slot,Guid Instance,long Deadline);
public sealed record LocalLostLandSession(LocalLostLandRun Run) : IModuleState
{
    public ImmutableDictionary<uint,LocalLostLandGround> Ground {get;init;}=ImmutableDictionary<uint,LocalLostLandGround>.Empty;
    public ushort NextSlot {get;init;}=2000;
    public LocalLostLandWarp? Warp {get;init;}
    public ImmutableDictionary<int,long> Cooldowns {get;init;}=ImmutableDictionary<int,long>.Empty;
    public long Period {get;init;}
    public int Warning {get;init;}
    public bool Ended {get;init;}
    public bool Reported {get;init;}
    public bool Due
    {
        get
        {
            var time=Run.Time;
            // The clock starts on the first C37 and does not stop at the next
            // doorway. Even if the new room never finishes loading, N31 is due.
            return !Ended&&(time.Expired||Run.Loaded&&(time.Period!=Period
                ||time.MinutesLeft is 1 or 5&&time.MinutesLeft!=Warning||Warp?.Deadline<=time.ElapsedMs));
        }
    }

    // A stale module left after the normal town-return path cannot be reused.
    public static LocalLostLandSession? Current(SessionSnapshot snapshot)
    {
        if(snapshot.Get<LocalAccountSnapshot>() is not {} a||snapshot.Get<LocalLostLandSession>() is not {} s
            ||snapshot.Get<LocalDungeonState>() is not {Definition.Id:LocalLostLandRun.Dungeon} d
            ||!s.Run.Current(a)||!d.Current(a)||d.RunId!=s.Run.Visit.RunId||d.Scene?.MapId!=s.Run.Room.MapId)return null;
        return s;
    }

    public (LocalLostLandSession Next,ImmutableArray<LocalLostLandGround> Drops) Roll(uint monster,Random random)
    {
        var rows=ImmutableArray.CreateBuilder<LocalLostLandGround>();
        ushort slot=NextSlot;
        void Add(uint item,uint quantity=1)
        {
            rows.Add(new(200000u+slot,slot,item,quantity,Run.Visit));slot=checked((ushort)(slot+1));
        }
        if(monster is not (>=69700 and <=69704 or 69708 or 37080))
        {
            if(monster is 69578 or 69756)Add(10092741);
            if(monster==69753)Add(10092764);
            uint crystal=Run.Room.MapId switch
            {
                11204 or >=38030 and <=38048=>10092845,
                >=38000 and <=38021=>10092846,
                11250 or >=38050 and <=38062=>10092847,
                >=11220 and <=11232=>10092848,
                11247 or 11248 or 11249=>10092849,
                >=11200 and <=11219 or 11251 or 11252=>10092844,
                _=>0
            };
            // Reference balance, not a probability inferred from PVF.
            if(crystal==10092849)Add(crystal);
            else if(crystal!=0&&monster is 69646 or 69584 or 69591 or 69625 or 69660 or 69619 or 69634)
                Add(crystal,(uint)random.Next(3,6));
            else if(crystal!=0&&random.Next(2)==0)Add(crystal);
        }
        return (this with {NextSlot=slot,Ground=Ground.AddRange(rows.Select(r=>KeyValuePair.Create(r.Key,r)))},rows.ToImmutable());
    }
}

public sealed partial record LocalLostLandRun
{
    internal LocalLostLandRun Warp(LocalAccountSnapshot account,LocalLostLandWarp warp)
    {
        var now=Require(account,warp.Visit);
        if(warp.Deadline<=now.ElapsedMs||warp.Target!=LocalLostLandItems.Destination(warp.Item)
            ||warp.Target==Room.MapId||warp.Target==0)throw new InvalidDataException("Lost Land capsule expired or changed");
        return Enter(places.Values.Single(c=>c.Room.MapId==warp.Target));
    }
}

public static class LocalLostLandItems
{
    public static bool Ticket(uint item)=>item is 10093452 or 10147358;
    public static uint Destination(uint item)=>item switch
    {
        10093342=>11200,10093343=>38039,10093344=>38018,10093345=>38061,10093346=>11220,_=>0
    };
    private static bool Recovery(uint item)=>item is >=10093469 and <=10093472 or >=10092913 and <=10092942;
    public static bool Supply(uint item)=>Destination(item)!=0||Recovery(item)||item is
        10092741 or 10092764 or >=10092955 and <=10092958 or 10093341 or 10093473;
    public static IEnumerable<uint> TemplateIds=>LocalLostLandShop.TemplateIds.Concat(LocalLostLandChest.TemplateIds)
        .Concat(new uint[]{10093452,10147358,10092741,10092764,10093341,10093473,10001558,10093078,10093079,10093080})
        .Concat(Enumerable.Range(10092844,12).Select(id=>(uint)id))
        .Concat(Enumerable.Range(10092741,732).Select(id=>(uint)id).Where(Supply)).Distinct();

    public static LocalItemAsset Source(LocalAssetsSnapshot assets,uint item,ushort slot)
        =>assets.Items.SingleOrDefault(r=>r.Location==0&&r.Slot==slot&&r.Template.TemplateId==item
            &&r.Template.Kind==LocalItemKind.Stackable&&r.Count>0&&!r.Attributes.Locked&&r.InstanceId!=Guid.Empty
            &&(r.Attributes.ExpiresAt is null||r.Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
            ??throw new InvalidDataException("Lost Land source stack moved, locked or expired");

    public static (LocalLostLandSession State,LocalAssetsSnapshot Assets) Use(LocalAccountSnapshot a,LocalAssetsSnapshot assets,
        LocalLostLandSession s,LocalItemAsset source)
    {
        uint item=source.Template.TemplateId;long now=s.Run.Time.ElapsedMs;
        bool forest=item is 10092741 or 10092764;
        int group=Recovery(item)?0:item is >=10092955 and <=10092958?10:Destination(item)!=0?3:-(int)item;
        if(!Supply(item)||!LocalLostLandShop.WithinLevel(item,a.Selected!.Level)||s.Cooldowns.GetValueOrDefault(group)>now
            ||forest&&s.Run.Room.MapId is not (11204 or >=38030 and <=38048 and not (38045 or 38047))
            ||item is 10093341 or 10093473&&s.Run.ActiveHunter is null)
            throw new InvalidDataException("Lost Land supply conditions not met");
        uint target=Destination(item);
        if(target!=0)
        {
            if(target==s.Run.Room.MapId||s.Warp?.Deadline>now)throw new InvalidDataException("Lost Land warp pending or redundant");
            return (s with {Warp=new(s.Run.Visit,target,item,source.Slot,source.InstanceId,now+10_000)},assets);
        }
        var next=LocalAssetMutations.Consume(a,assets,new LocalAssetDebit(source.InstanceId,1,source));
        var run=item==10093341?s.Run.RemoveHunter(a,s.Run.Visit,s.Run.ActiveHunter!.Value):s.Run;
        return (s with {Run=run,Cooldowns=s.Cooldowns.SetItem(group,now+(forest||Recovery(item)?10_000:60_000))},next);
    }

    public static (LocalLostLandSession State,LocalAssetsSnapshot Assets) Move(LocalAccountSnapshot a,LocalAssetsSnapshot assets,
        LocalLostLandSession s,LocalDungeonMoveCommand move)
    {
        LocalLostLandRun run;
        if(s.Warp is {} warp&&s.Run.Rooms.Any(room=>room.MapId==warp.Target&&room.X==move.X&&room.Y==move.Y))
        {
            var source=Source(assets,warp.Item,warp.Slot);
            if(source.InstanceId!=warp.Instance)throw new InvalidDataException("Lost Land capsule replaced");
            run=s.Run.Warp(a,warp);
            assets=LocalAssetMutations.Consume(a,assets,new LocalAssetDebit(source.InstanceId,1,source));
            s=s with {Cooldowns=s.Cooldowns.SetItem(3,run.Time.ElapsedMs+60_000)};
        }
        else run=s.Run.Move(a,s.Run.Visit,move);
        return (s with {Run=run,Warp=null,Ground=s.Ground.Clear()},assets);
    }
}
