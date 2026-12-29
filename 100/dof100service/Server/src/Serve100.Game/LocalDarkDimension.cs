using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// 与剧情船 77/0 分离。角色按周推进次元，跨角色共用御魔值、阶段箱和阻截进度。
public sealed record LocalDarkBoard(int Day,int Week,int Guard,int TraceCount,int Completed,int Personal,int Total,uint Awarded)
{
    public int Next=>Completed%20+1;
    public uint Reset=>checked((uint)new DateTimeOffset(DateOnly.FromDayNumber(Week+7).ToDateTime(new(6,0)),TimeSpan.FromHours(8)).ToUnixTimeSeconds());
    public uint Resolve(uint request)
    {
        if(request==LocalDarkDimension.Trace)
            return Guard>=5?request:throw new InvalidDataException("御魔值不足 5 点");
        uint actual=LocalDarkDimension.First+(uint)Next-1;
        if(request!=LocalDarkDimension.First&&request!=actual)throw new InvalidDataException("庭院只能进入下一次元");
        return actual;
    }
}

public static class LocalDarkDimension
{
    public const int Gate=188;
    public const uint Trace=9650,First=400000897,Last=400000916;
    public const uint TraceReward=490017326,FloorBox=490016958,VictoryBox=490016959;
    public const string Prefix="dark-clear:";
    public static bool Courtyard(uint id)=>id is >=First and <=Last;
    public static bool Supported(uint id)=>id==Trace||Courtyard(id);
    public static bool Allowed(LocalCharacter c)=>c.Level>=100&&c.Gameplay.Initialized&&c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12217)!=0;
    public static readonly ImmutableArray<uint> Dungeons=[Trace,..Enumerable.Range((int)First,20).Select(n=>(uint)n)];
    private static string Key(LocalDungeonState run)=>Prefix+run.RunId.ToString("N");
    private sealed record Clear(int Day,uint Dungeon);
    public static LocalDarkBoard Read(ImmutableArray<LocalAbaddonHistory> history,ushort character,DateTimeOffset now)
    {
        var today=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime.AddHours(-6));
        int day=today.DayNumber,week=day-((int)today.DayOfWeek+3)%7;
        int guard=150,traces=0,completed=0,personal=0,total=0;
        uint awarded=0;
        var byDay=new SortedDictionary<int,int>();
        foreach(var hero in history)
        foreach(var row in hero.Receipts.Values)
        {
            if(!row.Key.StartsWith(Prefix,StringComparison.Ordinal))continue;
            var clear=JsonSerializer.Deserialize<Clear>(row.Input);
            if(clear is null||!Supported(clear.Dungeon)||clear.Day>day||clear.Day<0)
                throw new InvalidDataException("Invalid Dark Dimension receipt");
            byDay.TryAdd(clear.Day,0);
            if(clear.Dungeon==Trace)
            {
                byDay[clear.Day]+=5;
                if(hero.Character==character&&clear.Day==day)traces++;
                continue;
            }
            if(clear.Day<week)continue;
            int index=(int)(clear.Dungeon-First),points=index/2+1;
            awarded|=1u<<index;
            total+=points;
            if(hero.Character==character){completed++;personal+=points;}
        }
        int previous=byDay.Count==0?day:byDay.First().Key;
        foreach(var (date,cost) in byDay)
        {
            guard=Math.Min(300,guard+150*(date-previous))-cost;
            if(guard<0)throw new InvalidDataException("Invalid Dark Dimension guard history");
            previous=date;
        }
        return new(day,week,Math.Min(300,guard+150*(day-previous)),traces,completed,personal,total,awarded);
    }

    // FreshRoot DarkDimensionCN.ObserveGroup。首图没有加载完整三人时，后续投影不能补记。
    public static LocalBlackCrowEliteTeam? ObserveTeam(LocalDungeonState run,LocalBlackCrowEliteTeam? projected)
    {
        if(run is not {Gate:Gate,Definition:{Id:Trace} map,Phase:LocalDungeonPhase.Loading,PartyMemberCount:1}
            ||run.RunId==Guid.Empty||projected is not {Kind:LocalBlackCrowEliteTeam.DarkGroup,Members.Length:3}
            ||projected.Owner!=run.CharacterId)return null;
        if(run.InitializedRooms.IsEmpty)return (run.Room??map.Start)==map.Start?projected:null;
        return run.TraceTeam?.SameTraceTeam(projected)==true?run.TraceTeam:null;
    }

    // 与当局 C40、C41 已提交的同一轮次收据对照。单独用币、普通通关和已退场的队员不算。
    private static bool EliteRescue(LocalCharacter hero,LocalAssetsSnapshot assets,LocalDungeonState run,LocalBlackCrowEliteTeam? current)
    {
        if(run is not {PartyMemberCount:1,TraceTeam:{} team,Death:null,LastRevived:true,DeathCycle:>0,TitleGmKill:false}
            ||!team.SameTraceTeam(current)||team.Owner!=hero.Id||hero.Gameplay.Progression.Hp==0
            ||run.Room is not {} room||!run.Definition!.IsBossRoom(room))return false;
        string cycle=$"{run.RunId:N}:{run.DeathCycle}";
        return assets.Receipts.TryGetValue("death:"+cycle,out var fallen)&&fallen.Result=="self-forfeit-hp0"
            &&assets.Receipts.TryGetValue("revive:"+cycle,out var revival)&&revival.Input==fallen.Input
            &&revival.Result=="coin:-1;hp/mp:maximum";
    }

    public static (LocalCharacter Character,LocalAssetsSnapshot Assets,long Mail,LocalDarkBoard Board) Complete(
        LocalCharacter c,LocalAssetsSnapshot assets,LocalDungeonState run,string death,LocalDarkBoard board,
        Func<uint,LocalItemTemplate?>? templates,DateTimeOffset now,LocalBlackCrowEliteTeam? current=null)
    {
        if(!run.DungeonCleared||run.Gate!=Gate||run.Definition is not {} definition||run.RunId==Guid.Empty
            ||!assets.Receipts.ContainsKey(death)||assets.Receipts.ContainsKey(Key(run))||run.CharacterId!=c.Id
            ||board.Resolve(run.RequestedDungeon)!=definition.Id)
            throw new InvalidDataException("Dark Dimension run is not the current stage");
        var rewards=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        void Grant(uint item)=>rewards.Add(LocalGiftBoxRules.Grant(templates?.Invoke(item)
            ??throw new InvalidDataException($"Missing Dark Dimension reward {item}"),1,now));
        if(definition.Id==Trace)
        {
            if(EliteRescue(c,assets,run,current))c=LocalTitleQuestRules.Credit(c,6540);
            if(board.TraceCount<5)Grant(TraceReward);
            board=board with {Guard=board.Guard-5,TraceCount=board.TraceCount+1};
        }
        else
        {
            int points=(board.Next+1)/2;
            uint bit=1u<<(board.Next-1);
            if((board.Awarded&bit)==0)Grant(FloorBox);
            if(board.Total<110&&board.Total+points>=110)Grant(VictoryBox);
            board=board with {Completed=board.Completed+1,Personal=board.Personal+points,Total=board.Total+points,Awarded=board.Awarded|bit};
        }
        string key=Key(run);
        long mail=0;
        if(rewards.Count>0)
        {
            var delivered=LocalMailboxRules.DeliverGift(c.Id,c.Gameplay.Mailbox,key,
                new("冥域时空","冥域时空通关奖励","请领取本次通关奖励。",0,rewards.ToImmutable()),checked((uint)now.ToUnixTimeSeconds()));
            if(!delivered.Created)throw new InvalidDataException("Dark Dimension duplicate mail");
            mail=delivered.MailId;
            c=c with {Gameplay=c.Gameplay with {Mailbox=delivered.Next}};
        }
        var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(new Clear(board.Day,definition.Id)),death);
        return (c,LocalReceiptAdditions.Append(assets,receipt),mail,board);
    }

    public static ushort RequireClear(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run)
    {
        if(!run.Current(account)||!assets.Current(account)||!run.DungeonCleared||run.Gate!=Gate||run.Definition is not {} dungeon
            ||run.Room is not {} room||room.X!=dungeon.BossX||room.Y!=dungeon.BossY||!LocalDungeonCombatRules.RoomCleared(run,room)
            ||!assets.Receipts.TryGetValue(Key(run),out var receipt)||!assets.Receipts.ContainsKey(receipt.Result))
            throw new InvalidDataException("Missing Dark Dimension boss receipt");
        return LocalDungeonNavigation.ActorBase(run);
    }
}
