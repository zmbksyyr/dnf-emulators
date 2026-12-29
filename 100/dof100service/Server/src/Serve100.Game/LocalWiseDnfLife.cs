using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// 活动 2585“机智的畅玩探索”。规则来自 PVF event/chn_event/chn_epictheoryintroduction.evt，
// 请求、应答和状态字段来自成品服抓包与客户端反编译，见 Docs/Modules/WiseDnfLife.md。
public enum LocalWiseDnfLifeAction : byte { LevelGift=1,Mission=2,Guide=3,Refresh=4,SelectBuff=5,SelectSet=6 }
public enum LocalWiseDnfLifeStatus { Unchanged,Changed,Rejected }
public readonly record struct LocalWiseDnfLifeRequest(LocalWiseDnfLifeAction Action,int First,int Second);
public sealed record LocalWiseDnfLifeCommand(LocalWiseDnfLifeRequest Request) : SessionCommand;

public readonly record struct LocalWiseDnfLifeMission(int Progress,int Claimed);
public sealed record LocalWiseDnfLifeState
{
    public byte Level {get;init;}=1;
    public int Experience {get;init;}
    // 第 n 位对应 n+1 级礼物。
    public ulong Gifts {get;init;}
    public int WeeklyExperience {get;init;}
    public long Day {get;init;}
    public long Week {get;init;}
    public long LastLoginDay {get;init;}
    public ImmutableSortedDictionary<int,LocalWiseDnfLifeMission> Missions {get;init;}=ImmutableSortedDictionary<int,LocalWiseDnfLifeMission>.Empty;
    public int GuideFlags {get;init;}
    // 下标为增益号 1–6，0 不用。
    public ImmutableArray<byte> BuffCounts {get;init;}=[0,0,0,0,0,0,0];
    public byte ActiveBuff {get;init;}
    public int SelectedSet {get;init;}
    public string Version {get;init;}="";
    // 已计入在线秒数的时钟位置，由存档层使用。
    [JsonIgnore] public long? OnlineThrough {get;init;}
    public LocalWiseDnfLifeMission Mission(int id)=>Missions.GetValueOrDefault(id);
}

public sealed record LocalWiseDnfLifeOutcome(LocalWiseDnfLifeStatus Result,LocalAccountSnapshot Account,
    LocalWiseDnfLifeState State,LocalAssetsSnapshot? Assets=null,LocalAssetsSnapshot? BeforeAssets=null,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>BeforeAssets is not null&&Assets is {} assets?[Account,assets]:[];
}

public interface ILocalWiseDnfLifeStore
{
    Task<LocalWiseDnfLifeState> ReadWiseDnfLifeAsync(LocalAccountSnapshot account,CancellationToken token);
    // 不涉及物品的改动（领经验、领增益、引导标记、选择）只写活动文档。
    Task<LocalWiseDnfLifeState> SaveWiseDnfLifeAsync(LocalAccountSnapshot account,LocalWiseDnfLifePlan plan,CancellationToken token);
    // 带物品的领取与活动文档在同一个事务里提交。
    ValueTask<IPreparedLocalAssetsWrite> PrepareWiseDnfLifeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,LocalWiseDnfLifePlan plan,CancellationToken token);
}

public sealed record LocalWiseDnfLifeDefinition(int Id,byte Type,byte Reset,bool Sequence,
    ImmutableArray<(int Goal,int Experience)> Stages,uint RewardCount=0)
{
    public ImmutableArray<uint> Dungeons {get;init;}=[];
    public int Limit=>Stages[^1].Goal;
}
public readonly record struct LocalWiseDnfLifeLevel(int Required,uint Item,byte Buff);

public sealed record LocalWiseDnfLifePlan
{
    public LocalWiseDnfLifeState Before {get;}
    public LocalWiseDnfLifeState After {get;}
    public LocalWiseDnfLifeRequest Request {get;}
    public uint RewardTemplate {get;}
    public uint RewardCount {get;}
    private LocalWiseDnfLifePlan(LocalWiseDnfLifeState before,LocalWiseDnfLifeRequest request)
    {
        (Before,Request)=(before,request);
        (After,RewardTemplate,RewardCount)=LocalWiseDnfLifeRules.Advance(before,request);
    }
    public static LocalWiseDnfLifePlan Create(LocalWiseDnfLifeState before,LocalWiseDnfLifeRequest request)=>new(before,request);
}

public static class LocalWiseDnfLifeRules
{
    public const int EventId=2585,MaximumLevel=50,Buffs=6;
    public const uint Coin=490023476;
    private static readonly ImmutableArray<uint> Guidance=[100000151,100002511,100002512];
    // reset 0=每日、1=每周、2=赛季；type 同 PVF。
    public static readonly ImmutableArray<LocalWiseDnfLifeDefinition> Missions=
    [
        new(0,1,0,false,[(1,10)],5),
        new(1,5,0,false,[(2,10)],2),
        new(2,2,0,false,[(1200,10)],2),
        new(3,18,0,false,[(5,10)],5){Dungeons=Guidance},
        new(4,19,0,false,[(4,30)],10),
        new(5,1,1,false,[(3,70)],10),
        new(6,5,1,false,[(20,70)],10),
        new(7,2,1,false,[(7200,70)],10),
        new(8,18,1,false,[(20,70)],10){Dungeons=Guidance},
        new(9,24,1,false,[(2,70)],20),
        new(10,20,1,false,[(2,70)],20),
        new(11,1,2,true,Stage(1,2,3,5,7,9,11,14,17,20,24,28,32,36,40)),
        new(12,5,2,true,Stage(20,40,80,140,220,320,440,580,740,920,1120,1320,1520,1720,1920)),
        new(13,22,2,true,Stage(156,312,512,762,1062,1462,2062,2862,4062,5562,7562,9562,11562,13562,15562)),
        new(14,2,2,true,Stage(3600,10800,21600,36000,54000,79200,111600,154800,208800,273600,352800,446400,554400,684000,835200)),
        new(15,27,2,true,Stage(5,10,15,30,45,60,80,100,120,140,170,200,250,300,380)),
        new(16,8,2,true,Stage(500,1200,2200,3700,6100,9700,14500,20500,28500,38500,48500,58500,68500,78500,88500)),
        new(17,7,2,true,Stage(8,16,32,56,88,128,168,216,264,320,376,440,504,568,632)),
        new(18,6,2,true,Stage(50,100,150,250,350,500,650,850,1050,1300,1550,1850,2150,2450,2750)),
        new(19,4,2,true,Stage(20,50,80,130,180,260,340,460,580,730,880,1080,1280,1480,1680)),
        new(20,18,2,true,Stage(20,40,60,100,140,200,260,350,440,560,680,800,950,1100,1250)){Dungeons=[..Guidance,100000003]},
        new(21,24,2,true,Stage(2,3,4,5,6,7,8,9,10,12,14,16,18,20,22)),
        new(22,21,2,true,Stage(20,40,60,90,120,170,220,290,360,460,580,700,820,940,1060))
    ];
    // [level info]：升到该级所需经验、等级礼（物品或增益次数，数量都是 1）。
    public static readonly ImmutableArray<LocalWiseDnfLifeLevel> Levels=
    [
        new(0,0,1),new(20,0,2),new(30,0,3),new(30,0,4),new(30,490023595,0),new(50,0,5),new(50,0,6),new(50,490023481,0),new(50,490023483,0),new(50,490023600,0),
        new(70,490023482,0),new(70,0,1),new(70,0,2),new(70,0,3),new(70,0,4),new(100,0,5),new(100,0,6),new(100,490023601,0),new(100,490023480,0),new(100,0,1),
        new(130,0,2),new(130,0,3),new(130,490023481,0),new(160,0,4),new(160,490023601,0),new(160,490023483,0),new(190,0,5),new(190,0,6),new(190,0,1),new(220,0,3),
        new(220,0,4),new(220,490023602,0),new(250,0,2),new(250,0,4),new(250,0,5),new(280,0,6),new(280,0,1),new(280,490023602,0),new(310,490023480,0),new(310,490023478,0),
        new(310,0,2),new(340,490023482,0),new(340,0,4),new(340,490023665,0),new(370,0,5),new(370,0,6),new(370,0,4),new(380,490023482,0),new(380,490023665,0),new(380,490023477,0)
    ];
    // [epic part set]：增益 5 可指定的套装。客户端收发的都是编号 31–62，这里按编号顺序存套装码。
    public const int FirstSet=31;
    public const byte SetBuff=5;
    public static readonly ImmutableArray<int> Sets=
    [
        14009,14013,14301,14309,14311,14602,14606,14615,14903,14909,14912,15205,15208,15212,14017,14617,
        14917,15217,14018,14618,14918,15218,14019,14619,14919,15219,14316,14916,15216,14318,14319,14616
    ];
    /// <summary>套装编号（31–62）对应的 PVF 套装码，0 表示没有这个编号。</summary>
    public static int SetCode(int index)=>index>=FirstSet&&index<FirstSet+Sets.Length?Sets[index-FirstSet]:0;
    /// <summary>本次进智慧的引导时生效的增益；没选、没次数或没指定套装时为空。</summary>
    public static LocalWisdomBuff EntryBuff(LocalWiseDnfLifeState state,byte job)
    {
        byte kind=state.ActiveBuff;
        if(kind is 0 or >Buffs||state.BuffCounts[kind]==0)return default;
        var buff=new LocalWisdomBuff(kind,kind switch
        {
            LocalWisdomBuff.Weapon=>job,LocalWisdomBuff.EpicSet=>state.SelectedSet,LocalWisdomBuff.Mythic=>state.BuffCounts[kind],_=>0
        });
        return buff.Valid?buff:default;
    }
    /// <summary>能领到该增益次数的探索等级。</summary>
    public static IEnumerable<int> BuffLevels(int buff)=>Levels.Select((row,i)=>(row.Buff,Level:i+1)).Where(row=>row.Buff==buff).Select(row=>row.Level);
    public static IEnumerable<uint> RewardTemplates=>Levels.Where(row=>row.Item!=0).Select(row=>row.Item).Append(Coin).Distinct();
    private static ImmutableArray<(int,int)> Stage(params int[] goals)
    {
        int[] experience=[5,10,20,30,35,40,45,50,55,60,60,60,60,60,60];
        return goals.Select((goal,i)=>(goal,experience[i])).ToImmutableArray();
    }

    // 每日 06:00、每周四 06:00（UTC+8）换期。时钟倒退不重置。
    public static LocalWiseDnfLifeState Roll(LocalWiseDnfLifeState state,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        if(period.Day>state.Day)
            state=state with {Day=period.Day,Missions=state.Missions.RemoveRange(Missions.Where(m=>m.Reset==0).Select(m=>m.Id))};
        if(period.Week>state.Week)
            state=state with {Week=period.Week,WeeklyExperience=0,Missions=state.Missions.RemoveRange(Missions.Where(m=>m.Reset==1).Select(m=>m.Id))};
        return state;
    }
    /// <summary>换期后补登录次数和在线秒数。跨过重置点时，只把重置之后的部分计入新一期。</summary>
    public static LocalWiseDnfLifeState Visit(LocalWiseDnfLifeState state,DateTimeOffset now,long onlineSeconds)
    {
        state=Roll(state,now);
        if(state.LastLoginDay<state.Day)
            state=Apply(state with {LastLoginDay=state.Day},[new(1)]);
        if(onlineSeconds<=0)return state;
        var local=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        long day=(long)local.TimeOfDay.TotalSeconds,week=day+((int)local.DayOfWeek-(int)DayOfWeek.Thursday+7)%7*86400L;
        foreach(var mission in Missions.Where(m=>m.Type==2))
            state=Add(state,mission,Math.Min(onlineSeconds,mission.Reset switch{0=>day,1=>week,_=>onlineSeconds}));
        return Daily(state);
    }
    public static LocalWiseDnfLifeState Apply(LocalWiseDnfLifeState state,ImmutableArray<LocalActivityFact> facts)
    {
        foreach(var fact in facts)
        {
            if(fact.Type==LocalActivityFacts.ExplorationBuffUsed&&fact.Amount is >=LocalWisdomBuff.Armor and <=LocalWisdomBuff.EpicSet&&state.BuffCounts[fact.Amount]>0)
            {
                byte left=(byte)(state.BuffCounts[fact.Amount]-1);
                state=state with {BuffCounts=state.BuffCounts.SetItem(fact.Amount,left),
                    ActiveBuff=left==0&&state.ActiveBuff==fact.Amount?(byte)0:state.ActiveBuff};
            }
            foreach(var mission in Missions)
                if(mission.Type==fact.Type&&(mission.Dungeons.IsEmpty||mission.Dungeons.Contains(fact.Dungeon)))
                    state=Add(state,mission,fact.Amount);
        }
        return Daily(state);
    }
    private static LocalWiseDnfLifeState Add(LocalWiseDnfLifeState state,LocalWiseDnfLifeDefinition mission,long amount)
    {
        var row=state.Mission(mission.Id);
        int next=(int)Math.Min(mission.Limit,row.Progress+Math.Max(0,amount));
        return next==row.Progress?state:state with {Missions=state.Missions.SetItem(mission.Id,row with {Progress=next})};
    }
    // 任务 4 是前四个每日任务的完成数，与是否已领取无关。
    private static LocalWiseDnfLifeState Daily(LocalWiseDnfLifeState state)
    {
        int done=Missions.Take(4).Count(m=>state.Mission(m.Id).Progress>=m.Limit);
        var row=state.Mission(4);
        return done==row.Progress?state:state with {Missions=state.Missions.SetItem(4,row with {Progress=done})};
    }

    public static (LocalWiseDnfLifeState After,uint Template,uint Count) Advance(LocalWiseDnfLifeState state,LocalWiseDnfLifeRequest request)
    {
        switch(request.Action)
        {
            case LocalWiseDnfLifeAction.LevelGift:
            {
                int level=request.First;
                if(level is <1 or >MaximumLevel||level>state.Level)throw Refuse("Exploration level is not reached");
                ulong bit=1UL<<(level-1);
                if((state.Gifts&bit)!=0)throw Refuse("Exploration level gift is already claimed");
                var gift=Levels[level-1];
                state=state with {Gifts=state.Gifts|bit};
                if(gift.Buff==0)return (state,gift.Item,1);
                if(state.BuffCounts[gift.Buff]==byte.MaxValue)throw Refuse("Exploration buff count is full");
                return (state with {BuffCounts=state.BuffCounts.SetItem(gift.Buff,(byte)(state.BuffCounts[gift.Buff]+1))},0,0);
            }
            case LocalWiseDnfLifeAction.Mission:
            {
                if(request.First<0||request.First>=Missions.Length)throw Refuse("Unknown exploration mission");
                var mission=Missions[request.First];var row=state.Mission(mission.Id);int stage=request.Second;
                if(stage<0||stage>=mission.Stages.Length||row.Progress<mission.Stages[stage].Goal)throw Refuse("Exploration mission is not complete");
                // 分阶段任务的已领字段是已领阶段数，其余任务是位掩码。
                if(mission.Sequence?row.Claimed!=stage:(row.Claimed&1<<stage)!=0)throw Refuse("Exploration mission stage is not claimable");
                state=state with {Missions=state.Missions.SetItem(mission.Id,row with
                    {Claimed=mission.Sequence?stage+1:row.Claimed|1<<stage})};
                return (Gain(state,mission.Stages[stage].Experience),mission.RewardCount==0?0:Coin,mission.RewardCount);
            }
            case LocalWiseDnfLifeAction.Guide:
                if(request.First is <0 or >30)throw Refuse("Unknown exploration guide");
                return (state with {GuideFlags=state.GuideFlags|1<<request.First},0,0);
            case LocalWiseDnfLifeAction.SelectBuff:
                if(request.First is <0 or >Buffs||request.First!=0&&state.BuffCounts[request.First]==0)throw Refuse("Exploration buff is not owned");
                return (state with {ActiveBuff=(byte)request.First},0,0);
            case LocalWiseDnfLifeAction.SelectSet:
                if(request.First!=0&&SetCode(request.First)==0)throw Refuse("Unknown exploration set");
                return (state with {SelectedSet=request.First},0,0);
            default:
                throw Refuse("Unsupported exploration request");
        }
        static InvalidDataException Refuse(string reason)=>new(reason);
    }
    private static LocalWiseDnfLifeState Gain(LocalWiseDnfLifeState state,int amount)
    {
        int level=state.Level,experience=checked(state.Experience+amount);
        // Levels[level] 是下一级，满级后经验继续累积但不再升级。
        while(level<MaximumLevel&&experience>=Levels[level].Required)experience-=Levels[level++].Required;
        return state with {Level=(byte)level,Experience=experience,WeeklyExperience=checked(state.WeeklyExperience+amount)};
    }
    public static void Validate(LocalWiseDnfLifeState state)
    {
        if(state.Level is <1 or >MaximumLevel||state.Experience<0||state.WeeklyExperience<0||state.Gifts>>MaximumLevel!=0
            ||state.BuffCounts.IsDefault||state.BuffCounts.Length!=Buffs+1||state.ActiveBuff>Buffs
            ||state.Missions.Any(row=>row.Key<0||row.Key>=Missions.Length||row.Value.Progress<0||row.Value.Claimed<0))
            throw new InvalidDataException("wise_dnf_life fields are out of range");
    }
}

public sealed class LocalWiseDnfLifeExecutor(ILocalWiseDnfLifeStore store,ILocalAssetsStore inventory,ILocalItemTemplates templates,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWiseDnfLifeCommand {Request:var request})return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var state=new LocalWiseDnfLifeState();
        if(account.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))
            return Reject("No current selected character");
        try
        {
            state=await store.ReadWiseDnfLifeAsync(account,token);
            if(request.Action==LocalWiseDnfLifeAction.Refresh)
                return Effect(new(LocalWiseDnfLifeStatus.Unchanged,account,state));
            var plan=LocalWiseDnfLifePlan.Create(state,request);
            if(plan.After==state)return Effect(new(LocalWiseDnfLifeStatus.Unchanged,account,state));
            if(plan.RewardTemplate==0)
                return Effect(new(LocalWiseDnfLifeStatus.Changed,account,await store.SaveWiseDnfLifeAsync(account,plan,token)));
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await inventory.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            if(templates.Get(plan.RewardTemplate) is not {Kind:LocalItemKind.Stackable} template)
                return Reject("Exploration reward template is unavailable: "+plan.RewardTemplate);
            // 真实 PVF 奖励带期限，属性和 Raw119 必须使用同一份发放时间。
            var grant=LocalGiftBoxRules.Grant(template,plan.RewardCount,clock?.Invoke()??DateTimeOffset.UtcNow);
            var after=LocalAssetMutations.PlanChange(account,assets,[],[grant],new());
            var write=await store.PrepareWiseDnfLifeAsync(account,assets,after,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,after);
                return new("LocalWiseDnfLife",Prepared:new Prepared(write,new(LocalWiseDnfLifeStatus.Changed,write.ProposedAccount,
                    plan.After,write.ProposedAssets,assets),new(LocalWiseDnfLifeStatus.Rejected,account,state,Reason:"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryPersistenceException error){return Reject("Persistence:"+error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}

        CommandEffect Reject(string reason)=>Effect(new(LocalWiseDnfLifeStatus.Rejected,account,state,Reason:reason));
    }
    private static CommandEffect Effect(LocalWiseDnfLifeOutcome outcome)=>new("LocalWiseDnfLife",outcome);
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalWiseDnfLifeOutcome success,LocalWiseDnfLifeOutcome rollback):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=Effect(success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return Effect(rollback);}
        }
        public void Dispose()=>write.Dispose();
    }
}
