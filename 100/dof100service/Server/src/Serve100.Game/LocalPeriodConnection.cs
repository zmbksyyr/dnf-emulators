using System.Collections.Immutable;

namespace Serve100.Game;

// "周末累计在线得好礼 / 悠然的冒险签到" (event 387).
// PVF event/periodconnectionkeepingevent.evt:
//   [keeping connection info as period] row 1: 5400 seconds -> 490023630 x 1
//   [accu reward info] 四档依次为 490023631..634，按各自的达成位、领取位判断。
// 00B55720 将档位加 100 后连续写入两次，00B557F0 从 N1761 的下一次签到序号取值。
// The store includes the current selected session in its read-only projection.
// A successful claim persists that projection together with the reward.
public enum LocalPeriodConnectionAction { Query, Sign, ClaimFirst, ClaimSecond, ClaimThird, ClaimFourth }
public enum LocalPeriodConnectionStatus { Unchanged, Changed, Replay, Invalid }

public sealed record LocalPeriodConnectionState(uint Edition,uint CurrentPeriod,long OnlineSeconds,uint ReachedMask,
    uint ClaimedMask,uint SignedCount,long ObservedAt,string Version="")
{
    public static LocalPeriodConnectionState Default=>new(2,1,0,0,0,0,0);
    [System.Text.Json.Serialization.JsonIgnore] public long WeekStart {get;init;}
    [System.Text.Json.Serialization.JsonIgnore] public long LastSignedWeek {get;init;}
    // Timestamp through which full seconds have been included by the store.
    [System.Text.Json.Serialization.JsonIgnore] public long? OnlineThrough {get;init;}
}

public sealed record LocalPeriodConnectionCommand(LocalPeriodConnectionAction Action,uint SignOrdinal=0) : SessionCommand;

public sealed record LocalPeriodConnectionOutcome(LocalPeriodConnectionStatus Result,LocalAccountSnapshot Account,
    LocalPeriodConnectionState State,LocalAssetsSnapshot? Assets,uint Index=0,uint RewardTemplate=0,uint RewardCount=0,
    bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is {} assets?[Account,assets]:[];
}

public interface ILocalPeriodConnectionStore
{
    Task<LocalPeriodConnectionState> ReadPeriodConnectionAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PreparePeriodConnectionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalPeriodConnectionPlan plan,CancellationToken token);
}

public sealed class LocalPeriodConnectionPlan
{
    public LocalPeriodConnectionState Before {get;}
    public LocalPeriodConnectionState After {get;}
    public LocalAssetsSnapshot Assets {get;}
    public LocalPeriodConnectionAction Action {get;}
    private LocalPeriodConnectionPlan(LocalPeriodConnectionState before,LocalPeriodConnectionState after,
        LocalAssetsSnapshot assets,LocalPeriodConnectionAction action)=>(Before,After,Assets,Action)=(before,after,assets,action);
    public static LocalPeriodConnectionPlan Create(LocalPeriodConnectionState before,LocalAssetsSnapshot assets,LocalPeriodConnectionAction action)
    {
        if(action==LocalPeriodConnectionAction.Query)throw new InvalidDataException("Period connection query has no durable change");
        return new(before,LocalPeriodConnectionRules.Advance(before,action),assets,action);
    }
    public void Validate()
    {
        if(After!=LocalPeriodConnectionRules.Advance(Before,Action))
            throw new InvalidDataException("Period connection plan is not the authorized next state");
    }
}

public static class LocalPeriodConnectionRules
{
    public const uint EventId=387;
    public const uint QueryAction=1,ClickAction=2;
    public const uint SignIndex=1,ClaimFirstIndex=0x65;
    public const uint SignRewardTemplate=490023630;
    public const uint ClaimFirstRewardTemplate=490023631;
    public const uint ClaimSecondRewardTemplate=490023632;
    public const uint ClaimThirdRewardTemplate=490023633;
    public const uint ClaimFourthRewardTemplate=490023634;
    public static readonly uint[] RewardTemplates=
        [SignRewardTemplate,ClaimFirstRewardTemplate,ClaimSecondRewardTemplate,ClaimThirdRewardTemplate,ClaimFourthRewardTemplate];
    public const long SignSeconds=5400,ProperDungeonSeconds=60;
    public static int Tier(LocalPeriodConnectionAction action)=>action is >=LocalPeriodConnectionAction.ClaimFirst and <=LocalPeriodConnectionAction.ClaimFourth
        ?(int)action-(int)LocalPeriodConnectionAction.ClaimFirst+1:0;
    public static bool CanClaim(LocalPeriodConnectionState state,int tier)=>tier is >=1 and <=4&&state.SignedCount>=tier&&(state.ClaimedMask&(1u<<tier))==0;
    public const uint MaximumSigned=5;
    // On-wire accumulated-reward masks use bit n for the n-th completed sign.
    public const uint FirstClaimMask=1u<<1;
    public static bool CanSign(LocalPeriodConnectionState state)=>
        state.SignedCount<MaximumSigned&&state.OnlineSeconds>=SignSeconds
        &&(state.WeekStart==0||state.LastSignedWeek<state.WeekStart);
    // 原生 N1761 发送前整体左移一位。数据库按第 0..4 位保存各档达标。
    public static LocalPeriodConnectionState Reached(LocalPeriodConnectionState state)=>CanSign(state)
        ?state with {ReachedMask=state.ReachedMask|(1u<<(int)state.SignedCount)}:state;
    public static bool FirstClaimed(LocalPeriodConnectionState state)=>(state.ClaimedMask&FirstClaimMask)!=0;
    public static bool CanClaimFirst(LocalPeriodConnectionState state)=>CanClaim(state,1);
    public static uint AccumulatedReachedMask(uint signedCount)
    {
        uint mask=0;
        for(uint count=1;count<=4&&count<=signedCount;count++)mask|=1u<<(int)count;
        return mask;
    }
    public static LocalPeriodConnectionState Advance(LocalPeriodConnectionState before,LocalPeriodConnectionAction action)
    {
        var after=action switch
        {
            LocalPeriodConnectionAction.Sign when CanSign(before)=>Reached(before) with
                {OnlineSeconds=0,SignedCount=checked(before.SignedCount+1),LastSignedWeek=before.WeekStart},
            _ when CanClaim(before,Tier(action))=>before with
                {ClaimedMask=before.ClaimedMask|(1u<<Tier(action))},
            _=>throw new InvalidDataException("Period connection action is not eligible in the current state")
        };
        return after with {Version=""};
    }
}

public sealed class LocalPeriodConnectionExecutor(ILocalPeriodConnectionStore store,ILocalAssetsStore inventory,ILocalItemTemplates items,
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPeriodConnectionCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        LocalPeriodConnectionState state;
        try{state=await store.ReadPeriodConnectionAsync(account,token);}
        catch(LocalEntryLeaseException)
        {
            return Invalid(account,LocalPeriodConnectionState.Default,assets,"Durable owner changed");
        }
        catch(LocalEntryPersistenceException error)
        {
            return new("LocalPeriodConnection",new LocalPeriodConnectionOutcome(LocalPeriodConnectionStatus.Invalid,account,
                LocalPeriodConnectionState.Default,assets,Reason:"Persistence:"+error.Phase));
        }
        catch(InvalidDataException error)
        {
            return new("LocalPeriodConnection",new LocalPeriodConnectionOutcome(LocalPeriodConnectionStatus.Invalid,account,
                LocalPeriodConnectionState.Default,assets,Reason:error.Message));
        }
        if(request.Action==LocalPeriodConnectionAction.Query)
            return new("LocalPeriodConnection",new LocalPeriodConnectionOutcome(LocalPeriodConnectionStatus.Unchanged,account,state,assets));
        if(account.Selected is not {} actor||!LocalEntryRules.Owns(account,context.SessionId))
            return Invalid(account,state,assets,"No current selected character");
        if(assets is null||!assets.Current(account))assets=await inventory.ReadAssetsAsync(account,token);
        LocalAssetsRules.Validate(assets,account);
        int tier=LocalPeriodConnectionRules.Tier(request.Action);
        bool signing=request.Action==LocalPeriodConnectionAction.Sign;
        if(!signing&&tier==0)return Invalid(account,state,assets,"Invalid cumulative reward");
        uint templateId=LocalPeriodConnectionRules.RewardTemplates[tier];
        uint index=signing?state.SignedCount+1:100u+(uint)tier;
        if(signing&&(!LocalPeriodConnectionRules.CanSign(state)||request.SignOrdinal!=0&&request.SignOrdinal!=index))
            return Invalid(account,state,assets,"Invalid ordinal, insufficient time or sign limit reached");
        if(!signing&&!LocalPeriodConnectionRules.CanClaim(state,tier))
        {
            if(state.SignedCount>=tier&&(state.ClaimedMask&(1u<<tier))!=0)
                return new("LocalPeriodConnection",new LocalPeriodConnectionOutcome(LocalPeriodConnectionStatus.Replay,account,state,assets,
                    index,templateId,1));
            return Invalid(account,state,assets,"Cumulative reward is not reached");
        }
        try
        {
            DateTimeOffset now=clock?.Invoke()??DateTimeOffset.UtcNow;
            if(items.Get(templateId) is not {Kind:LocalItemKind.Stackable,PvfGiftItem:true} template)
                return Invalid(account,state,assets,"Event 387 reward template is unavailable");
            var grant=LocalGiftBoxRules.Grant(template,1,now);
            var after=LocalPeriodConnectionRules.Advance(state,request.Action);
            string slot=request.Action==LocalPeriodConnectionAction.Sign?$"sign:{state.SignedCount+1}":$"accu:{tier}";
            var receipt=new LocalRewardReceipt($"event:387:{state.ObservedAt}:{slot}",
                $"event=387;generation={state.ObservedAt};signed={state.SignedCount};online={state.OnlineSeconds};claimed={state.ClaimedMask}",
                $"{templateId}:1");
            if(assets.Receipts.TryGetValue(receipt.Key,out var prior))
            {
                if(prior.Input!=receipt.Input||prior.Result!=receipt.Result)return Invalid(account,state,assets,"Reward receipt conflicts with its original input or result");
                return new("LocalPeriodConnection",new LocalPeriodConnectionOutcome(LocalPeriodConnectionStatus.Replay,account,state,assets,
                    index,templateId,1));
            }
            var nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[grant],new(),receipt);
            var write=await store.PreparePeriodConnectionAsync(account,assets,LocalPeriodConnectionPlan.Create(state,nextAssets,request.Action),token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,actor,nextAssets);
                var outcome=new LocalPeriodConnectionOutcome(LocalPeriodConnectionStatus.Changed,write.ProposedAccount,
                    after with {Version=state.Version},write.ProposedAssets,index,templateId,1,true);
                return new("LocalPeriodConnection",Prepared:new Prepared(write,outcome,state,assets));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Invalid(account,state,assets,"Durable owner changed");}
        catch(LocalEntryPersistenceException error){return Invalid(account,state,assets,"Persistence:"+error.Phase);}
        catch(InvalidDataException error){return Invalid(account,state,assets,error.Message);}
    }

    private static CommandEffect Invalid(LocalAccountSnapshot account,LocalPeriodConnectionState state,LocalAssetsSnapshot? assets,string reason)=>
        new("LocalPeriodConnection",new LocalPeriodConnectionOutcome(LocalPeriodConnectionStatus.Invalid,account,state,assets,Reason:reason));

    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalPeriodConnectionOutcome success,
        LocalPeriodConnectionState before,LocalAssetsSnapshot assets):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalPeriodConnection",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException)
            {
                write.Dispose();
                return Invalid(success.Account,before,assets,"Commit rolled back");
            }
        }
        public void Dispose()=>write.Dispose();
    }
}
