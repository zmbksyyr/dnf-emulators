using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSupportState(string Version,bool Claimed,long Started,long Expires,bool Tutorial,int UserType,
    LocalReturnAttendance? Attendance=null,bool HasPeriod=false)
{
    public bool Eligible(long now)=>UserType==1&&!Claimed&&Started<=now&&now<Expires;
    public bool Active(long now)=>Started<=now&&now<Expires;
    public bool ReturnEvent(long now)=>HasPeriod&&UserType==1&&Active(now);
}

/// <summary>
/// 回归活动签到（event/chn_event/200114_newreturnsystem/chn_event_returnsystem.evt），与成品服 return_system.Extra 同名字段：
/// EventAttendanceDays 已签到天数（每个游戏日首次登录 +1，最多 14）、EventAttendanceClaimedMask 第 N 天已领取位、
/// EventAttendanceDayKey 最后计入的游戏日、EventDungeonPlayClears/EventDungeonPlayClaimedCount 推荐地下城次数与已领档数、
/// EventDailyCoinsEarned 当日获得的活动币、EventWelcomeClaimed 活动欢迎礼。
/// </summary>
public sealed record LocalReturnAttendance(int Days,int ClaimedMask,int DayKey,int DungeonClears,int DungeonClaimed,int CoinsEarned,bool WelcomeClaimed)
{
    public const int MaxDays=14;
    public const int ClearsPerTier=10;
    public int NextDungeonTier=>DungeonClaimed<MaxDays&&DungeonClears>=(DungeonClaimed+1)*ClearsPerTier?DungeonClaimed+1:0;
    public bool IsClaimed(int day)=>(ClaimedMask&(1<<(day-1)))!=0;
    public int NextClaim=>Enumerable.Range(1,Math.Min(Days,MaxDays)).FirstOrDefault(day=>!IsClaimed(day));
    public int Claimable=>Enumerable.Range(1,Math.Min(Days,MaxDays)).Count(day=>!IsClaimed(day));
    /// <summary>游戏日：东八区 06:00 换日，yyyyMMdd（成品服 12-22 01:41 记为 20261221）。</summary>
    public static int DayKeyOf(DateTimeOffset now)
    {
        var day=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        return day.Year*10000+day.Month*100+day.Day;
    }
}

public enum LocalReturnClaim:byte { None,Welcome=1,Attendance=2,Dungeon=4 }
public sealed record LocalSupportCommand(bool Claim,bool Attendance=false,bool Tutorial=false,LocalReturnClaim Event=LocalReturnClaim.None):SessionCommand;
public sealed record LocalSupportOutcome(string Status,LocalSupportState? State=null,LocalAccountSnapshot? Account=null,
    LocalAssetsSnapshot? Assets=null,ImmutableArray<LocalItemAsset> Rewards=default):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Status=="Claimed"?[Account!,Assets!]:[];
}

public interface ILocalSupportStore
{
    Task<LocalSupportState?> ReadSupportAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token);
    /// <summary>新游戏日首次登录计入一天签到；返回写入后的状态，不支持时返回 null。</summary>
    Task<LocalSupportState?> TouchAttendanceAsync(LocalAccountSnapshot account,LocalSupportState original,DateTimeOffset now,CancellationToken token)
        =>Task.FromResult<LocalSupportState?>(null);
    /// <summary>记下回归支援引导已看过；返回写入后的状态，不支持时返回 null。</summary>
    Task<LocalSupportState?> CompleteSupportTutorialAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token)
        =>Task.FromResult<LocalSupportState?>(null);
    ValueTask<IPreparedLocalAssetsWrite> PrepareSupportAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalSupportPlan plan,CancellationToken token);
}

public sealed class LocalSupportPlan
{
    public LocalSupportState Original {get;}
    public DateTimeOffset At {get;}
    public LocalAssetsSnapshot Assets {get;}
    /// <summary>0 = 欢迎礼包；1..14 = 回归签到第几天。</summary>
    public int AttendanceDay {get;}
    public int DungeonTier {get;private init;}
    public bool EventWelcome {get;private init;}
    private LocalSupportPlan(LocalSupportState original,DateTimeOffset now,LocalAssetsSnapshot assets,int day=0)
        =>(Original,At,Assets,AttendanceDay)=(original,now,assets,day);

    public static LocalSupportPlan CreateAttendance(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalSupportState profile,
        DateTimeOffset now,ILocalItemTemplates items,ImmutableArray<uint> rewards,LocalReturnClaim kind=LocalReturnClaim.Attendance)
    {
        int day=kind switch {
            LocalReturnClaim.Welcome when profile.Attendance is {WelcomeClaimed:false}=>1,
            LocalReturnClaim.Dungeon=>profile.Attendance?.NextDungeonTier??0,
            LocalReturnClaim.Attendance=>profile.Attendance?.NextClaim??0,_=>0};
        if(!profile.ReturnEvent(now.ToUnixTimeSeconds())||day<=0||day>rewards.Length)throw new InvalidDataException("No return reward to claim");
        if(items.Get(rewards[day-1]) is not {Kind:LocalItemKind.Stackable} item||item.TemplateId!=rewards[day-1])
            throw new InvalidDataException("Attendance reward template is unavailable");
        var assets=LocalAssetMutations.PlanChange(account,before,[],[LocalGiftBoxRules.Grant(item,1,now)],new(),preferQuickSlots:false);
        return new(profile,now,assets,kind==LocalReturnClaim.Attendance?day:0)
            {DungeonTier=kind==LocalReturnClaim.Dungeon?day:0,EventWelcome=kind==LocalReturnClaim.Welcome};
    }

    public static LocalSupportPlan Create(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalSupportState profile,
        DateTimeOffset now,ILocalItemTemplates items)
    {
        if(!profile.Eligible(now.ToUnixTimeSeconds()))throw new InvalidDataException("Support gift unavailable");
        LocalAssetGrant Gift(uint id)
        {
            var item=items.Get(id);
            if(item is not {Kind:LocalItemKind.Stackable,StackLimit:1,AccountCommonInventory:false,PvfGiftItem:true}
                ||item.TemplateId!=id||item.RelativeLifetimeSeconds!=7*86400)
                throw new InvalidDataException("Support gift template is unavailable");
            return LocalGiftBoxRules.Grant(item,1,now);
        }
        var assets=LocalAssetMutations.PlanChange(account,before,[],[Gift(490017645),Gift(490017641)],new(),preferQuickSlots:false);
        return new(profile,now,assets);
    }
}

public sealed class LocalSupportExecutor(ILocalSupportStore store,ILocalAssetsStore inventory,ILocalItemTemplates items,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null,ImmutableArray<uint> attendance=default,ImmutableArray<uint> dungeonRewards=default):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalSupportCommand request)return await inner.ExecuteAsync(command,context,token);
        CommandEffect Result(string status,LocalSupportState? state=null)=>new("LocalSupport",new LocalSupportOutcome(status,state));
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {} actor||!LocalEntryRules.Owns(account,context.SessionId)
            ||account.Phase is not (LocalEntryPhase.TownReady or LocalEntryPhase.TownLoading))return Result("Selection");
        try
        {
            var now=clock?.Invoke()??DateTimeOffset.UtcNow;
            var state=await store.ReadSupportAsync(account,now,token);
            if(request.Tutorial)
            {
                if(account.Phase!=LocalEntryPhase.TownReady)return Result("Scene",state);
                state=await store.CompleteSupportTutorialAsync(account,now,token);
                return Result(state is {Tutorial:true}?"TutorialCompleted":"Unavailable",state);
            }
            if(request.Attendance||request.Event!=LocalReturnClaim.None)return await AttendanceAsync(request,state,account,actor,now,context,token);
            if(state is null||items.Get(490017645) is null||items.Get(490017641) is null)return Result("Unavailable");
            if(!request.Claim)return Result("Projected",state);
            if(!state.Eligible(now.ToUnixTimeSeconds()))return Result("Unavailable",state);
            if(account.Phase!=LocalEntryPhase.TownReady
                ||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
                ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
                return Result("Scene");
            var before=await inventory.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(before,account);
            var plan=LocalSupportPlan.Create(account,before,state,now,items);
            token.ThrowIfCancellationRequested();
            var write=await store.PrepareSupportAsync(account,before,plan,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,actor,plan.Assets);
                var granted=LocalAssetMutations.Granted(before,write.ProposedAssets);
                var ids=granted.Select(g=>g.InstanceId).ToHashSet();
                var rows=write.ProposedAssets.Items.Where(x=>x.Location==0&&ids.Contains(x.InstanceId))
                    .OrderBy(x=>x.Slot).ToImmutableArray();
                if(rows.Length!=2||granted.Length!=2||rows.Any(x=>x.Count!=1)
                    ||!rows.Select(x=>x.Template.TemplateId).Order().SequenceEqual(new uint[]{490017641,490017645}))
                    throw new InvalidDataException("Support gift inventory mismatch");
                var success=new LocalSupportOutcome("Claimed",state with {Claimed=true},write.ProposedAccount,write.ProposedAssets,rows);
                return new("LocalSupport",Prepared:new Prepared(write,success,Result("Commit")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryPersistenceException){return Result("Persistence");}
        catch(InvalidDataException){return Result("InvalidOrFull");}
    }

    // 投影（N1811）时把新游戏日计入签到；领取时发放最早一天未领的奖励并写回领取位，两步都在 return_system 文档里。
    private async ValueTask<CommandEffect> AttendanceAsync(LocalSupportCommand request,LocalSupportState? state,LocalAccountSnapshot account,LocalCharacter actor,
        DateTimeOffset now,CommandContext context,CancellationToken token)
    {
        CommandEffect Result(string status,LocalSupportState? current=null)=>new("LocalSupport",new LocalSupportOutcome(status,current));
        var kind=request.Attendance?LocalReturnClaim.Attendance:request.Event;
        var rewards=kind switch {LocalReturnClaim.Dungeon=>dungeonRewards,LocalReturnClaim.Welcome=>[490023252u],_=>attendance};
        if(state is not {Attendance:{} progress}||!state.ReturnEvent(now.ToUnixTimeSeconds())||rewards.IsDefaultOrEmpty)
            return Result("Unavailable",state);
        if(kind==LocalReturnClaim.Attendance&&progress.DayKey!=LocalReturnAttendance.DayKeyOf(now)&&progress.Days<LocalReturnAttendance.MaxDays)
            state=await store.TouchAttendanceAsync(account,state,now,token)??state;
        if(!request.Claim)return Result("Projected",state);
        if(kind switch {LocalReturnClaim.Dungeon=>state.Attendance!.NextDungeonTier==0,LocalReturnClaim.Welcome=>state.Attendance!.WelcomeClaimed,
            _=>state.Attendance!.NextClaim==0})
            return Result("Unavailable",state);
        if(account.Phase!=LocalEntryPhase.TownReady
            ||context.Snapshot.Get<LocalChannelState>() is {Kind:not LocalChannelKind.Town}
            ||!LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>()))
            return Result("Scene",state);
        var before=await inventory.ReadAssetsAsync(account,token);
        LocalAssetsRules.Validate(before,account);
        var plan=LocalSupportPlan.CreateAttendance(account,before,state,now,items,rewards,kind);
        token.ThrowIfCancellationRequested();
        var write=await store.PrepareSupportAsync(account,before,plan,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,before,actor,plan.Assets);
            uint template=rewards[plan.EventWelcome?0:Math.Max(plan.DungeonTier,plan.AttendanceDay)-1];
            var granted=LocalAssetMutations.Granted(before,write.ProposedAssets);
            var ids=granted.Select(g=>g.InstanceId).ToHashSet();
            var rows=write.ProposedAssets.Items.Where(x=>ids.Contains(x.InstanceId)).ToImmutableArray();
            if(rows.Length!=1||rows[0].Template.TemplateId!=template)throw new InvalidDataException("Attendance reward inventory mismatch");
            var claimed=state with {Attendance=plan.EventWelcome?state.Attendance! with {WelcomeClaimed=true}
                :plan.DungeonTier!=0?state.Attendance! with {DungeonClaimed=plan.DungeonTier}
                :state.Attendance! with {ClaimedMask=state.Attendance!.ClaimedMask|1<<(plan.AttendanceDay-1)}};
            var success=new LocalSupportOutcome("Claimed",claimed,write.ProposedAccount,write.ProposedAssets,rows);
            return new("LocalSupport",Prepared:new Prepared(write,success,Result("Commit")));
        }
        catch{write.Dispose();throw;}
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalSupportOutcome success,CommandEffect failed):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalSupport",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){return failed;}
        }
        public void Dispose()=>write.Dispose();
    }
}
