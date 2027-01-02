using System.Collections.Immutable;

namespace Serve100.Game;

// dpl-road-2021-v1。普通、试炼客户端分别查找频道类型 55、77。
public static class LocalRoad
{
    public const ushort Event=2613,NormalChannel=74,TrialChannel=77;
    public const ushort Introduction=8887,Invitation=8888;
    public static bool Meeting(LocalCharacter actor,LocalQuestDefinition quest)=>LocalFestivalCalendar.Active(Event)
        &&actor is {Level:100,Area:1}&&(quest.RoadMeeting,actor.Town) is (400001348,38) or (400001349,65);
    public const uint Start=100002691,Solo=400001317,Easy=400001318,Hard=400001319,Hero=400001320,
        Match=400001321,Duel=400002066;
    public static bool Is(uint id)=>id is Solo or Easy or Hard or Hero or Match or Duel;
    public static bool Race(uint id)=>id is Match or Duel;
    public static bool Trial(uint id)=>id is Solo or Duel;
    public static bool Channel(int channel)=>channel is NormalChannel or TrialChannel;
    public static bool Unlocked(LocalCharacter actor)=>actor is {Level:100,Gameplay.Initialized:true}
        &&actor.Gameplay.Quests.Cleared.GetValueOrDefault(Introduction)>0;
    public static int Week(DateTimeOffset now)=>checked((int)((now.ToUnixTimeSeconds()+7200)/604800));
    public static ushort FirstActor(byte cell)=>(ushort)(402+8*cell);
    public static int Lives(uint id)=>id is Easy or Hard or Hero?12:4;
    public static int Limit(uint id)=>id==Solo?608000:Race(id)?908000:0;
    public static IEnumerable<uint> CombatMaps()
    {
        foreach(uint id in new[]{Easy,Hard,Hero,Solo})
            for(int week=0;week<(id==Solo?5:1);week++)
                foreach(var room in RoadRooms.Line(id,week,[]))yield return room.Map;
        foreach(uint id in new[]{Match,Duel})
            foreach(int index in RoadRooms.DraftFor(id).Append(21))yield return RoadRooms.Pick(id,index).Map;
    }

    public static LocalDungeonDefinition Maze(uint id,int week,int[] choices)
    {
        var start=new LocalDungeonRoom(0,0,Start,[]);
        var rooms=RoadRooms.Line(id,week,choices).Select((row,i)=>new LocalDungeonRoom((byte)(i+1),0,row.Map,
            [..row.Monsters.Select((code,k)=>new LocalDungeonMonster(code,135,k==0?row.Kind:(byte)0,k==0){Dummy=k!=0})]));
        return new(id,100,0,9,0,start)
        {
            Rooms=[start,..rooms],Difficulty=Trial(id)?(byte)0:(byte)4,BasisLevel=135,EventDungeon=true,
            DisableExperience=true,DisableClearReward=true,DisableDrops=true,UsesOrdinaryRewards=false,
            UsesOrdinaryMonsterDrops=false,EntryFatigueCost=0,RoomFatigueCost=0
        };
    }
}

public sealed record LocalRoadCommand(ushort Op,int Channel,uint Id=0,int Position=0,ushort Sequence=0,
    byte[]? Payload=null,LocalDungeonDeathCommand? Kill=null):SessionCommand;
public sealed record LocalRoadRun(Guid Id,int Week,int Target,long? Started=null,ushort? LastLoad=null,
    bool Published=false,int Ready=0,int Shown=0):IModuleState;
public sealed record LocalRoadView(Guid Owner,long Epoch,ushort Actor,int Week,int Medal,int Ready,LocalRoadDraft? Draft=null):IModuleState;
public sealed record LocalRoadOutcome(string Status,LocalAccountSnapshot Account,LocalDungeonState? Scene=null,
    LocalRoadRun? Run=null,LocalRoadView? View=null,LocalRoadBook? Book=null,LocalAssetsSnapshot? Assets=null,
    string? Reason=null,LocalRoadDraft? Draft=null):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges
    {
        get
        {
            var changes=ImmutableArray.CreateBuilder<IModuleState>();
            if(Scene!=null)changes.Add(Scene);
            if(Run!=null)changes.Add(Run);
            if(View!=null)changes.Add(View);
            if(Assets!=null){changes.Add(Account);changes.Add(Assets);}
            return changes.ToImmutable();
        }
    }
}

public interface ILocalRoadStore:ILocalAssetsStore
{
    Task<(string? Raw,LocalRoadBook Book)> ReadRoadAsync(LocalAccountSnapshot account,int week,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareRoadAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter actor,LocalAssetsSnapshot after,string? previous,LocalRoadBook book,CancellationToken token);
}

public sealed record LocalRoadBook(int Week,int Medal=0,int Achieved=0,int Claimed=0,int ClaimedMedal=0,int Wins=0,
    int Duels=0,bool Title=false,uint BestNormal=0,uint BestSolo=0,Guid Last=default)
{
    public Dictionary<ushort,byte[]> Presets {get;init;}=[];
    public LocalRoadBook Current(int week)=>Week==week?this:Week>week?throw new InvalidDataException("Road week reversed"):
        this with {Week=week,Medal=0,Achieved=0,Claimed=0,ClaimedMedal=0};
    public int Available()=>(Achieved&~Claimed)|(Duels==50&&!Title?16:0);
    public LocalRoadBook Finish(uint id,Guid run,uint elapsed,int target)
    {
        if(Last==run||run==Guid.Empty||elapsed<8000||LocalRoad.Limit(id)>0&&elapsed>=LocalRoad.Limit(id))
            throw new InvalidDataException("Invalid road record");
        uint Best(uint old)=>old==0?elapsed:Math.Min(old,elapsed);
        var next=id switch
        {
            >=LocalRoad.Easy and <=LocalRoad.Hero=>this with {Medal=Math.Max(Medal,(int)(id-LocalRoad.Easy+1)),
                Achieved=Achieved|1,BestNormal=Best(BestNormal)},
            LocalRoad.Solo=>this with {Achieved=Achieved|4,BestSolo=Best(BestSolo)},
            LocalRoad.Match when elapsed<target=>this with {Achieved=Achieved|2,Wins=Math.Min(25,Wins+1)},
            LocalRoad.Duel when elapsed<target=>this with {Achieved=Achieved|8,Duels=Math.Min(50,Duels+1)},
            _=>this
        };
        return next with {Last=run};
    }
    public (LocalRoadBook Book,uint Prize) Claim(LocalRoadView view,byte[] body)
    {
        int flag=body switch
        {
            [1,<=2] when body[1]+1==Medal&&view.Medal==Medal=>1,[1,3]=>2,[1,4]=>4,[1,5]=>8,[0,5]=>16,_=>0
        };
        if(view.Week!=Week||(view.Ready&Available()&flag)==0)throw LocalUseItemRules.Refuse("请按最新战绩领取，普通三档每周仅可领取一次。");
        return (this with {Title=Title||flag==16,Claimed=Claimed|(flag&15),ClaimedMedal=flag==1?Medal:ClaimedMedal},
            flag switch {1=>490024488u+(uint)Medal,16=>490024509u,_=>490024492u});
    }
}

public sealed record LocalRoadDraft(uint Dungeon,int[] Slots,int[] Teams,int Turn,DateTimeOffset Until)
{
    public static LocalRoadDraft New(uint id,DateTimeOffset now)=>new(id,Enumerable.Repeat(-1,8).ToArray(),new int[8],0,now.AddSeconds(20));
    public IEnumerable<uint> Maps=>RoadRooms.DraftFor(Dungeon).Select(i=>RoadRooms.Pick(Dungeon,i).Map);
    public uint Map(int i)=>Slots[i]<0?0:RoadRooms.Pick(Dungeon,Slots[i]).Map;
    public LocalRoadDraft Pick(uint map,int position,DateTimeOffset now)
    {
        var options=RoadRooms.DraftFor(Dungeon).Except(Slots).ToList();
        int picked=options.FindIndex(i=>RoadRooms.Pick(Dungeon,i).Map==map);
        if(picked<0||position is <1 or >8||Slots[position-1]!=-1||Turn is not (0 or 3 or 4 or 7)||now>=Until)
            throw LocalUseItemRules.Refuse("请在本回合选择未用过的怪物和空位。");
        int[] slots=[..Slots],teams=[..Teams];
        slots[position-1]=options[picked];
        options.RemoveAt(picked);
        int turn=Turn+1;
        while(turn is 1 or 2 or 5 or 6)
        {
            var empty=Enumerable.Range(0,8).Where(i=>slots[i]<0).ToArray();
            int at=empty[Random.Shared.Next(empty.Length)],enemy=Random.Shared.Next(options.Count);
            slots[at]=options[enemy];teams[at]=1;options.RemoveAt(enemy);turn++;
        }
        return new(Dungeon,slots,teams,turn,now.AddSeconds(20));
    }
}
