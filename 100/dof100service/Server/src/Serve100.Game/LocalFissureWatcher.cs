using System.Collections.Immutable;

namespace Serve100.Game;

// 活动 143“裂缝注视者快车道”，规则来自 PVF event/specevent.evt。
public enum LocalFissureWatcherStatus { Unchanged,Changed,Invalid }
public sealed record LocalFissureWatcherCommand(byte Mission) : SessionCommand;
public sealed record LocalFissureWatcherQuery : SessionCommand;
public sealed record LocalFissureWatcherOutcome(LocalFissureWatcherStatus Result,LocalAccountSnapshot Account,LocalFissureWatcherState State,
    LocalAssetsSnapshot? Assets=null,LocalAssetsSnapshot? BeforeAssets=null,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>BeforeAssets is not null&&Assets is {} assets?[Account,assets]:[];
}
public sealed record LocalFissureWatcherState
{
    public long Day {get;init;}
    public long Week {get;init;}
    // 最近一次把“完成全部每日任务”计入累计天数的日期。
    public long CountedDay {get;init;}
    public ImmutableSortedDictionary<int,int> Progress {get;init;}=ImmutableSortedDictionary<int,int>.Empty;
    public ImmutableSortedSet<int> Claimed {get;init;}=[];
    public string Version {get;init;}="";
}
public sealed record LocalFissureWatcherMission(int Id,byte Reset,int Goal,uint Item,uint Count);
public interface ILocalFissureWatcherStore
{
    Task<LocalFissureWatcherState> ReadFissureWatcherAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareFissureWatcherAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAssetsSnapshot after,LocalFissureWatcherPlan plan,CancellationToken token);
}
public sealed record LocalFissureWatcherPlan
{
    public LocalFissureWatcherState Before {get;}
    public LocalFissureWatcherState After {get;}
    public LocalFissureWatcherMission Mission {get;}
    private LocalFissureWatcherPlan(LocalFissureWatcherState before,int mission,byte level)
    {
        Mission=LocalFissureWatcherRules.Missions.FirstOrDefault(row=>row.Id==mission)??throw new InvalidDataException("Unknown event 143 mission");
        if(!LocalFissureWatcherRules.Claimable(before,Mission,level))throw new InvalidDataException("Event 143 mission is not claimable");
        Before=before;After=before with {Claimed=before.Claimed.Add(mission)};
    }
    public static LocalFissureWatcherPlan Create(LocalFissureWatcherState before,int mission,byte level)=>new(before,mission,level);
}

public static class LocalFissureWatcherRules
{
    public const uint Dungeon=100002511;
    // event/specevent.evt 的 [minimum level] 适用于全部七项。进度按账号共享，领取看当前角色。
    public const byte MinimumLevel=100;
    // reset 0=每日、1=每周、2=活动期内累计。
    public static readonly ImmutableArray<LocalFissureWatcherMission> Missions=
    [
        new(1,0,1,490023471,5),new(2,0,5,490023471,5),new(3,0,10,490023472,1),new(4,1,50,490023473,1),
        new(5,2,5,490023474,2),new(6,2,20,490023474,3),new(7,2,500,490023666,1)
    ];
    public static IEnumerable<uint> RewardTemplates=>Missions.Select(row=>row.Item).Distinct();
    public static bool Claimable(LocalFissureWatcherState state,LocalFissureWatcherMission mission,byte level)
        =>level>=MinimumLevel&&!state.Claimed.Contains(mission.Id)&&state.Progress.GetValueOrDefault(mission.Id)>=mission.Goal;
    public static bool Counts(LocalActivityFact fact)=>fact is {Type:18,Dungeon:Dungeon};

    public static LocalFissureWatcherState Visit(LocalFissureWatcherState state,DateTimeOffset now)
    {
        var period=LocalOculusEntryRules.Periods(now);
        if(period.Day>state.Day)state=Clear(state,0) with {Day=period.Day};
        if(period.Week>state.Week)state=Clear(state,1) with {Week=period.Week};
        return Settle(Add(state,1,1));

        static LocalFissureWatcherState Clear(LocalFissureWatcherState state,byte reset)
        {
            var ids=Missions.Where(row=>row.Reset==reset).Select(row=>row.Id).ToArray();
            return state with {Progress=state.Progress.RemoveRange(ids),Claimed=state.Claimed.Except(ids)};
        }
    }
    public static LocalFissureWatcherState Apply(LocalFissureWatcherState state,ImmutableArray<LocalActivityFact> facts)
    {
        int clears=facts.Where(Counts).Sum(fact=>fact.Amount);
        foreach(int id in new[]{2,3,4,7})state=Add(state,id,clears);
        return Settle(state);
    }
    private static LocalFissureWatcherState Add(LocalFissureWatcherState state,int id,int amount)
        =>state with {Progress=state.Progress.SetItem(id,(int)Math.Min(Missions[id-1].Goal,(long)state.Progress.GetValueOrDefault(id)+amount))};
    private static LocalFissureWatcherState Settle(LocalFissureWatcherState state)
        =>state.CountedDay>=state.Day||Missions.Any(row=>row.Reset==0&&state.Progress.GetValueOrDefault(row.Id)<row.Goal)?state
            :Add(Add(state,5,1),6,1) with {CountedDay=state.Day};
    public static void Validate(LocalFissureWatcherState state)
    {
        if(state.Progress.Any(row=>row.Key<1||row.Key>Missions.Length||row.Value<0)||state.Claimed.Any(id=>id<1||id>Missions.Length))
            throw new InvalidDataException("spec_event fields are out of range");
    }
}

public sealed class LocalFissureWatcherExecutor(ILocalFissureWatcherStore store,ILocalAssetsStore inventory,ILocalItemTemplates templates,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalFissureWatcherCommand or LocalFissureWatcherQuery))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var state=new LocalFissureWatcherState();
        if(account.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))return Invalid("No current selected character");
        try
        {
            state=await store.ReadFissureWatcherAsync(account,token);
            if(command is not LocalFissureWatcherCommand request)
                return new("LocalFissureWatcher",new LocalFissureWatcherOutcome(LocalFissureWatcherStatus.Unchanged,account,state));
            var plan=LocalFissureWatcherPlan.Create(state,request.Mission,character.Level);
            var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
            if(assets is null||!assets.Current(account))assets=await inventory.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            if(templates.Get(plan.Mission.Item) is not {} template)return Invalid("Event 143 reward template is unavailable: "+plan.Mission.Item);
            var grant=LocalGiftBoxRules.Grant(template,plan.Mission.Count,clock?.Invoke()??DateTimeOffset.UtcNow);
            var after=LocalAssetMutations.PlanChange(account,assets,[],[grant],new());
            var write=await store.PrepareFissureWatcherAsync(account,assets,after,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,character,after);
                return new("LocalFissureWatcher",Prepared:new Prepared(write,new(LocalFissureWatcherStatus.Changed,write.ProposedAccount,
                    plan.After,write.ProposedAssets,assets),new(LocalFissureWatcherStatus.Invalid,account,state,Reason:"Commit rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryPersistenceException error){return Invalid("Persistence:"+error.Phase);}
        catch(InvalidDataException error){return Invalid(error.Message);}

        CommandEffect Invalid(string reason)=>new("LocalFissureWatcher",new LocalFissureWatcherOutcome(LocalFissureWatcherStatus.Invalid,account,state,Reason:reason));
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalFissureWatcherOutcome success,LocalFissureWatcherOutcome rollback):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalFissureWatcher",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return new("LocalFissureWatcher",rollback);}
        }
        public void Dispose()=>write.Dispose();
    }
}
