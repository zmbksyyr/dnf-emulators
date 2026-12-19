using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

// EV143 "裂缝注视者快车道". Only the captured daily-login claim is modelled:
// C1/614 action 1 grants the ordinary-bag ticket 490023471 x 5 once and
// persists the claim as a reward receipt. No other event task is inferred.
public enum LocalFissureWatcherStatus { Changed,Replay,Invalid }
public sealed record LocalFissureWatcherCommand(byte[] Payload) : SessionCommand;
public sealed record LocalFissureWatcherOutcome(LocalFissureWatcherStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalAssetsSnapshot? BeforeAssets=null,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is {} assets?[Account,assets]:[];
}

public static class LocalFissureWatcherRules
{
    public const uint DailyLoginTemplate=490023471,DailyLoginCount=5;
    public const string DailyLoginKey="fissure-watcher:daily-login";
    public const string DailyLoginInput="event:143:daily-login";
    public const string DailyLoginResult="claimed:490023471x5";
    public static bool IsDailyLoginClaim(ReadOnlySpan<byte> payload)
        =>payload.Length==16&&payload[0]==1&&payload[1..].IndexOfAnyExcept((byte)0)<0;
    public static bool DailyLoginClaimed(LocalAssetsSnapshot? assets)
        =>assets?.Receipts.ContainsKey(DailyLoginKey)==true;
}

public sealed class LocalFissureWatcherExecutor(ILocalAssetsStore store,ILocalItemTemplates templates,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalFissureWatcherCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(account.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))
            return new("LocalFissureWatcher",new LocalFissureWatcherOutcome(LocalFissureWatcherStatus.Invalid,account,assets,
                Reason:"No current selected character"));
        if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
        LocalAssetsRules.Validate(assets,account);
        if(!LocalFissureWatcherRules.IsDailyLoginClaim(request.Payload))
            return new("LocalFissureWatcher",new LocalFissureWatcherOutcome(LocalFissureWatcherStatus.Invalid,account,assets,
                Reason:"Unsupported event 143 claim request"));
        if(LocalFissureWatcherRules.DailyLoginClaimed(assets))
            return new("LocalFissureWatcher",new LocalFissureWatcherOutcome(LocalFissureWatcherStatus.Replay,account,assets));
        try
        {
            if(templates.Get(LocalFissureWatcherRules.DailyLoginTemplate) is not {} template
                ||template.TemplateId!=LocalFissureWatcherRules.DailyLoginTemplate
                ||!LocalItemRules.ValidTemplate(template)||template.Kind!=LocalItemKind.Stackable
                ||template.AccountCommonInventory||template.FateCollection||template.PetConsumable)
                return new("LocalFissureWatcher",new LocalFissureWatcherOutcome(LocalFissureWatcherStatus.Invalid,account,assets,
                    Reason:"Daily login reward template is unavailable"));
            // The ticket is a PVF gift item with a resource deadline. The local
            // template clamps that deadline to int.MaxValue, so the new core must
            // carry the same deadline in its Raw119 bytes.
            var attributes=new LocalItemAttributes(0,0,ExpiresAt:template.ResourceExpiration);
            ImmutableArray<byte> raw=default;
            if(template.ResourceExpiration is {} expiry)
            {
                var core=new byte[119];
                BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(56),checked((int)expiry));
                raw=ImmutableArray.Create(core);
            }
            var grant=new LocalAssetGrant(template,LocalFissureWatcherRules.DailyLoginCount,attributes,raw);
            var receipt=new LocalRewardReceipt(LocalFissureWatcherRules.DailyLoginKey,LocalFissureWatcherRules.DailyLoginInput,
                LocalFissureWatcherRules.DailyLoginResult);
            var nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[grant],new(),receipt);
            var nextCharacter=character with {Revision=checked(character.Revision+1)};
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
                var outcome=new LocalFissureWatcherOutcome(LocalFissureWatcherStatus.Changed,write.ProposedAccount,
                    write.ProposedAssets,BeforeAssets:assets,Apply:true);
                return new("LocalFissureWatcher",Prepared:new Prepared(write,outcome));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex)
        {
            return new("LocalFissureWatcher",new LocalFissureWatcherOutcome(LocalFissureWatcherStatus.Invalid,account,assets,
                Reason:ex.Message));
        }
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalFissureWatcherOutcome success):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalFissureWatcher",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return new("LocalFissureWatcher",
                new LocalFissureWatcherOutcome(LocalFissureWatcherStatus.Invalid,success.Account,success.BeforeAssets,
                    Reason:"Commit rolled back"));}
        }
        public void Dispose()=>write.Dispose();
    }
}
