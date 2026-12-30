using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalDailyAttendanceStatus { Changed,Replay,Invalid }
public sealed record LocalDailyAttendanceCommand(bool Bonus=false,bool Query=false) : SessionCommand;
public sealed record LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public LocalDailyAttendanceState? State {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is {} assets?[Account,assets]:[];
}

public sealed record LocalDailyAttendanceState(DateOnly Start,int Day,uint Claimed,uint BonusClaimed,string Version)
{
    public bool InPeriod=>Day is >=0 and <28;
    public uint Bit=>InPeriod?1u<<Day:0u;
    public bool Today=>(Claimed&Bit)!=0;
    public bool Yesterday=>Day>0&&(Claimed&(Bit>>1))!=0;
    public bool NewVisitor=>Today&&Claimed==Bit;
    // 007D7610 states 1/2 identify a new visitor. 007D8364 enables the bonus for states 1/3.
    public int BonusStatus=>!InPeriod||!NewVisitor&&!Yesterday?0:(NewVisitor?1:3)+((BonusClaimed&Bit)!=0?1:0);
    public bool CanClaim(bool bonus)=>InPeriod&&(bonus?BonusStatus is 1 or 3:!Today);
    public LocalDailyAttendanceState Claim(bool bonus)=>!CanClaim(bonus)?throw new InvalidDataException("Daily attendance reward is unavailable"):
        bonus?this with {BonusClaimed=BonusClaimed|Bit}:this with {Claimed=Claimed|Bit};
}

public interface ILocalDailyAttendanceStore
{
    Task<LocalDailyAttendanceState?> ReadDailyAttendanceAsync(LocalAccountSnapshot account,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareDailyAttendanceAsync(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        LocalCharacter character,LocalAssetsSnapshot after,LocalDailyAttendanceState state,bool bonus,CancellationToken token);
}

public static class LocalDailyAttendanceRules
{
    public static readonly ImmutableArray<uint> RewardTemplates=[490020530,490020531,490020532,490020533,490020534,490020535,490020536,490020537];
    public static DateOnly Date(DateTimeOffset now)=>DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime);
    public static long StartTime(DateOnly day)=>new DateTimeOffset(day.ToDateTime(new TimeOnly(6,0)),TimeSpan.FromHours(8)).ToUnixTimeSeconds();
    // Only the legacy single-character database has no native_account_doc.
    public const string FirstDayKey="daily-attendance-again:first-day";
    public static bool FirstDayClaimed(LocalAssetsSnapshot? assets)
        =>assets?.Receipts.ContainsKey(FirstDayKey)==true;
    public static LocalRewardReceipt FirstDayReceipt()
        =>new(FirstDayKey,"event:2586:first-day","claimed");
}

/// <summary>
/// Event 2586 uses the same account document as the GM event center.
/// </summary>
public sealed class LocalDailyAttendanceExecutor(ILocalAssetsStore store,ICommandExecutor inner,ILocalItemTemplates? items=null,
    Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDailyAttendanceCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(account.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))
            return new("LocalDailyAttendance",new LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus.Invalid,account,assets,
                Reason:"No current selected character"));
        CommandEffect Invalid(string reason)=>new("LocalDailyAttendance",new LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus.Invalid,account,assets,Reason:reason));
        try
        {
            if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            if(store is ILocalDailyAttendanceStore documents&&await documents.ReadDailyAttendanceAsync(account,token) is {} state)
            {
                if(request.Query||state.InPeriod&&(request.Bonus?(state.BonusClaimed&state.Bit)!=0:state.Today))
                    return new("LocalDailyAttendance",new LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus.Replay,account,assets){State=state});
                if(!state.CanClaim(request.Bonus)||account.Phase!=LocalEntryPhase.TownReady
                    ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
                    ||context.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)
                    return Invalid("Daily attendance requires an eligible day and a ready town");
                uint id=LocalDailyAttendanceRules.RewardTemplates[request.Bonus?0:1+state.Day%7];
                if(items?.Get(id) is not {Kind:LocalItemKind.Stackable} template||template.TemplateId!=id)
                    return Invalid("Daily attendance reward is unavailable");
                var now=clock?.Invoke()??DateTimeOffset.UtcNow;
                uint count=request.Bonus?10u:1u;
                string key=$"event:2586:{state.Start.DayNumber}:{state.Day}:{(request.Bonus?1:0)}:{state.Version}";
                var mailbox=LocalMailboxRules.DeliverAttendance(character.Id,character.Gameplay.Mailbox,key,"好礼天天见",
                    LocalGiftBoxRules.Grant(template,count,now),now);
                var recipient=character with {Gameplay=character.Gameplay with {Mailbox=mailbox}};
                var after=LocalAssetsRules.PlanChange(account,assets,[],[],new(),new LocalRewardReceipt(key,"2586",$"{id}:{count}"),recipient);
                var prepared=await documents.PrepareDailyAttendanceAsync(account,assets,recipient,after,state,request.Bonus,token);
                try
                {
                    LocalCommerceExecutor.ValidatePrepared(account,assets,recipient,after,prepared.ProposedAccount,prepared.ProposedAssets);
                    return new("LocalDailyAttendance",Prepared:new Prepared(prepared,new LocalDailyAttendanceOutcome(
                        LocalDailyAttendanceStatus.Changed,prepared.ProposedAccount,prepared.ProposedAssets,true){State=state.Claim(request.Bonus)}));
                }
                catch{prepared.Dispose();throw;}
            }
            if(request.Bonus)return Invalid("Daily attendance bonus requires account storage");
            if(request.Query||LocalDailyAttendanceRules.FirstDayClaimed(assets))
                return new("LocalDailyAttendance",new LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus.Replay,account,assets));
            var nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),LocalDailyAttendanceRules.FirstDayReceipt());
            var nextCharacter=character with {Revision=checked(character.Revision+1)};
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
                var outcome=new LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus.Changed,write.ProposedAccount,write.ProposedAssets,true);
                return new("LocalDailyAttendance",Prepared:new Prepared(write,outcome));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Invalid("Daily attendance owner or date changed");}
        catch(LocalEntryPersistenceException error){return Invalid(error.Phase);}
        catch(InvalidDataException ex){return Invalid(ex.Message);}
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalDailyAttendanceOutcome success):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalDailyAttendance",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return new("LocalDailyAttendance",
                new LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus.Invalid,success.Account,success.Assets,Reason:"Commit rolled back"));}
        }
        public void Dispose()=>write.Dispose();
    }
}
