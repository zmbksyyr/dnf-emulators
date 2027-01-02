using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

// 活动 2615“每周任务”，规则来自 PVF chn_weeklymissionrenewal.etc。没有成品服抓包，推断见 Docs/Modules/WeeklyMission.md。
public enum LocalWeeklyMissionStatus { Unchanged,Changed,Invalid }
public sealed record LocalWeeklyMissionCommand(int Grade,long? ShownWeek=null,ushort? ShownCharacter=null) : SessionCommand;
public sealed record LocalWeeklyMissionQuery : SessionCommand;
public sealed record LocalWeeklyMissionOutcome(LocalWeeklyMissionStatus Result,LocalAccountSnapshot Account,LocalWeeklyMissionState State,
    LocalAssetsSnapshot? Assets=null,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Assets is {} assets?[Account,assets]:[];
}
/// <summary>本周绑定的角色。Grades 按档位取位，零表示已绑定未领取。删除角色仍保留名额。</summary>
public sealed record LocalWeeklyMissionClaimer(ushort Character,string Name,byte Grades);
public sealed record LocalWeeklyMissionState
{
    public long Week {get;init;}
    public long LoginDay {get;init;}
    public ImmutableSortedDictionary<int,int> Progress {get;init;}=ImmutableSortedDictionary<int,int>.Empty;
    public ImmutableArray<LocalWeeklyMissionClaimer> Claimers {get;init;}=[];
    public string Version {get;init;}="";
}
public sealed record LocalWeeklyMissionDefinition(int Id,byte Fact,int Goal,int Points)
{
    public ImmutableHashSet<uint> Dungeons {get;init;}=[];
    public Func<uint,bool>? Accepts {get;init;}
}
public readonly record struct LocalWeeklyMissionReward(int Points,uint Item);
public interface ILocalWeeklyMissionStore
{
    Task<LocalWeeklyMissionState> ReadWeeklyMissionAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareWeeklyMissionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot after,LocalWeeklyMissionPlan plan,CancellationToken token);
}
public sealed record LocalWeeklyMissionPlan
{
    public LocalWeeklyMissionState Before {get;}
    public LocalWeeklyMissionState After {get;}
    public int Grade {get;}
    private LocalWeeklyMissionPlan(LocalWeeklyMissionState before,LocalCharacter character,int grade)
    {
        if(grade<0||grade>=LocalWeeklyMissionRules.Rewards.Length)throw new InvalidDataException("Unknown weekly mission grade");
        if(LocalWeeklyMissionRules.Points(before)<LocalWeeklyMissionRules.Rewards[grade].Points)
            throw new InvalidDataException("Weekly mission grade is not reached");
        var row=before.Claimers.FirstOrDefault(claimer=>claimer.Character==character.Id);
        if(row is null&&before.Claimers.Length>=LocalWeeklyMissionRules.Characters)
            throw new InvalidDataException("Weekly mission character limit reached");
        byte grades=row?.Grades??0,bit=(byte)(1<<grade);
        if((grades&bit)!=0)throw new InvalidDataException("Weekly mission grade is already claimed");
        var next=new LocalWeeklyMissionClaimer(character.Id,character.Name,(byte)(grades|bit));
        Before=before;Grade=grade;
        After=before with {Claimers=row is null?before.Claimers.Add(next):before.Claimers.Replace(row,next)};
    }
    public static LocalWeeklyMissionPlan Create(LocalWeeklyMissionState before,LocalCharacter character,int grade)=>new(before,character,grade);
}

public static class LocalWeeklyMissionRules
{
    public const int Characters=3;
    // 前三项的副本清单照抄 PVF [include condition list]；任务 3 的团本类型 2 3 6 7 由类型 20 的收据代表。
    public static readonly ImmutableArray<LocalWeeklyMissionDefinition> Missions=
    [
        new(1,7,12,20){Dungeons=[100000002,100000176,100000177,100000178,100000179,100000180,100000181,
            100000522,100000523,100000524,100000525]},
        new(2,LocalActivityFacts.DungeonClear,2,20){Dungeons=[8523,5416,5436,5422,100002670,400000389,100000007,100000213,
            100002669,100000386,100000381,100002668,100000521,100000526,100000527,100002663]},
        new(3,20,2,30),
        new(4,5,22,20),
        new(5,LocalActivityFacts.DungeonClear,10,30){Dungeons=[..LocalFarmingDungeonRules.ChallengeIds]},
        new(6,LocalActivityFacts.DungeonClear,20,30){Accepts=id=>LocalWeiyangTicket.IsDungeon(id)},
        new(7,LocalActivityFacts.DungeonClear,1,35){Accepts=id=>id is >=9739 and <=9749 or >=100000630 and <=100000639},
        new(8,0,3,20)
    ];
    public static readonly ImmutableArray<LocalWeeklyMissionReward> Rewards=
        [new(20,490023457),new(40,490023456),new(60,490023458),new(80,490023455),new(100,490023459)];
    public static IEnumerable<uint> RewardTemplates=>Rewards.Select(row=>row.Item);

    public static int Points(LocalWeeklyMissionState state)=>Math.Min(Rewards[^1].Points,
        Missions.Where(row=>state.Progress.GetValueOrDefault(row.Id)>=row.Goal).Sum(row=>row.Points));

    // 每周四 06:00（UTC+8）清空进度和领取角色；每个 06:00 起的一天内只计一次登录。时钟倒退不重置。
    public static LocalWeeklyMissionState CurrentWeek(LocalWeeklyMissionState state,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        return period.Week>state.Week?new(){Week=period.Week,LoginDay=state.LoginDay,Version=state.Version}:state;
    }
    public static LocalWeeklyMissionState Visit(LocalWeeklyMissionState state,DateTimeOffset now)
    {
        state=CurrentWeek(state,now);
        long day=LocalOculusEntryRules.Periods(now).Day;
        return day>state.LoginDay?Add(state,Missions[^1],1) with {LoginDay=day}:state;
    }
    private static bool Matches(LocalWeeklyMissionDefinition mission,LocalActivityFact fact)
        =>mission.Fact!=0&&mission.Fact==fact.Type
            &&(mission.Accepts?.Invoke(fact.Dungeon)??(mission.Dungeons.IsEmpty||mission.Dungeons.Contains(fact.Dungeon)));
    public static bool Counts(LocalActivityFact fact)=>Missions.Any(mission=>Matches(mission,fact));
    public static LocalWeeklyMissionState Apply(LocalWeeklyMissionState state,ImmutableArray<LocalActivityFact> facts)
    {
        foreach(var fact in facts)
            foreach(var mission in Missions)
                if(Matches(mission,fact))state=Add(state,mission,fact.Amount);
        return state;
    }
    private static LocalWeeklyMissionState Add(LocalWeeklyMissionState state,LocalWeeklyMissionDefinition mission,int amount)
        =>state with {Progress=state.Progress.SetItem(mission.Id,
            (int)Math.Min(mission.Goal,(long)state.Progress.GetValueOrDefault(mission.Id)+Math.Max(0,amount)))};
    public static void Validate(LocalWeeklyMissionState state)
    {
        if(state.Progress.Any(row=>row.Key<1||row.Key>Missions.Length||row.Value<0)||state.Claimers.Length>Characters
            ||state.Claimers.Any(row=>row.Character==0||string.IsNullOrEmpty(row.Name)||row.Grades>=1<<5)
            ||state.Claimers.Select(row=>row.Character).Distinct().Count()!=state.Claimers.Length)
            throw new InvalidDataException("weekly_mission fields are out of range");
    }

    public static string Key(long week,int grade)=>$"weekly-mission:{week}:{grade}";
    /// <summary>奖励发到领取角色的邮箱。同一周同一档的投递键固定，重复领取会被邮箱和收据同时拒绝。</summary>
    public static (LocalCharacter Character,LocalAssetsSnapshot Assets) Deliver(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalWeeklyMissionPlan plan,LocalItemTemplate template,DateTimeOffset now)
    {
        var character=account.Selected!;string key=Key(plan.Before.Week,plan.Grade);
        if(template.TemplateId!=Rewards[plan.Grade].Item)throw new InvalidDataException("Weekly mission reward template differs from its grade");
        if(assets.Receipts.ContainsKey(key))throw new InvalidDataException("Weekly mission grade is already mailed");
        var delivery=LocalMailboxRules.DeliverWeeklyMission(character.Id,character.Gameplay.Mailbox,key,LocalGiftBoxRules.Grant(template,1,now),now);
        if(!delivery.Created)throw new InvalidDataException("Weekly mission mail exists without its receipt");
        var next=character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}};
        return (next,LocalAssetsRules.PlanChange(account,assets,[],[],new(),
            new(key,JsonSerializer.Serialize(new{plan.Before.Week,plan.Grade,template.TemplateId}),"mailed"),next));
    }
}
public static partial class LocalMailboxRules
{
    // 奖励箱在 PVF 里带封装或删除时间，附件须和直接入包时一致。
    internal static (LocalMailboxState Next,long MailId,bool Created) DeliverWeeklyMission(ushort recipient,LocalMailboxState mailbox,
        string key,LocalAssetGrant grant,DateTimeOffset now)
        =>DeliverCore(recipient,mailbox,key,new("赛丽亚","每周任务","每周任务",0,[grant]),checked((uint)now.ToUnixTimeSeconds()),false,true,lifetimeDays:15);
}

public sealed class LocalWeeklyMissionExecutor(ILocalWeeklyMissionStore store,ILocalAssetsStore inventory,ILocalItemTemplates templates,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalWeeklyMissionCommand or LocalWeeklyMissionQuery))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var state=new LocalWeeklyMissionState();
        if(account.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))return Invalid("No current selected character");
        try
        {
            state=await store.ReadWeeklyMissionAsync(account,token);
            if(command is not LocalWeeklyMissionCommand request)
                return new("LocalWeeklyMission",new LocalWeeklyMissionOutcome(LocalWeeklyMissionStatus.Unchanged,account,state));
            if(request.ShownWeek is {} week&&week!=state.Week||request.ShownCharacter is {} id&&id!=character.Id)
                return Invalid("Weekly mission view has changed");
            var plan=LocalWeeklyMissionPlan.Create(state,character,request.Grade);
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await inventory.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            uint item=LocalWeeklyMissionRules.Rewards[plan.Grade].Item;
            if(templates.Get(item) is not {} template)return Invalid("Weekly mission reward template is unavailable: "+item);
            var (next,after)=LocalWeeklyMissionRules.Deliver(account,assets,plan,template,clock?.Invoke()??DateTimeOffset.UtcNow);
            var write=await store.PrepareWeeklyMissionAsync(account,assets,next,after,plan,token);
            try
            {
                LocalCommerceExecutor.ValidatePrepared(account,assets,next,after,write.ProposedAccount,write.ProposedAssets);
                return new("LocalWeeklyMission",Prepared:new Prepared(write,new(LocalWeeklyMissionStatus.Changed,write.ProposedAccount,
                    plan.After,write.ProposedAssets),new(LocalWeeklyMissionStatus.Invalid,account,state,Reason:"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Invalid("Account changed");}
        catch(LocalEntryPersistenceException error){return Invalid("Persistence:"+error.Phase);}
        catch(InvalidDataException error){return Invalid(error.Message);}

        CommandEffect Invalid(string reason)=>new("LocalWeeklyMission",new LocalWeeklyMissionOutcome(LocalWeeklyMissionStatus.Invalid,account,state,Reason:reason));
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalWeeklyMissionOutcome success,LocalWeeklyMissionOutcome rollback):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalWeeklyMission",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return new("LocalWeeklyMission",rollback);}
        }
        public void Dispose()=>write.Dispose();
    }
}
