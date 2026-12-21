using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSupportState(string Version,bool Claimed,long Started,long Expires,bool Tutorial,int UserType)
{
    public bool Eligible(long now)=>UserType==1&&!Claimed&&Started<=now&&now<Expires;
}

public sealed record LocalSupportCommand(bool Claim):SessionCommand;
public sealed record LocalSupportOutcome(string Status,LocalSupportState? State=null,LocalAccountSnapshot? Account=null,
    LocalAssetsSnapshot? Assets=null,ImmutableArray<LocalItemAsset> Rewards=default):IModuleOutcome
{
    public ImmutableArray<IModuleState> StateChanges=>Status=="Claimed"?[Account!,Assets!]:[];
}

public interface ILocalSupportStore
{
    Task<LocalSupportState?> ReadSupportAsync(LocalAccountSnapshot account,DateTimeOffset now,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareSupportAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalSupportPlan plan,CancellationToken token);
}

public sealed class LocalSupportPlan
{
    public LocalSupportState Original {get;}
    public DateTimeOffset At {get;}
    public LocalAssetsSnapshot Assets {get;}
    private LocalSupportPlan(LocalSupportState original,DateTimeOffset now,LocalAssetsSnapshot assets)
        =>(Original,At,Assets)=(original,now,assets);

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
    ICommandExecutor inner,Func<DateTimeOffset>? clock=null):ICommandExecutor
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
