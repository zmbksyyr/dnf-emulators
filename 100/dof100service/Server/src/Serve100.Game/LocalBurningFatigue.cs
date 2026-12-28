using System.Collections.Immutable;

namespace Serve100.Game;

// EV115 "燃烧疲劳" town HUD checkbox. Only the captured enable request
// (8-byte 01 00...00) is recognized; the enabled state is a character receipt
// projected as S0/476 with byte 2 set. No dungeon consumption or damage effect
// is implemented here.
public enum LocalBurningFatigueStatus { Changed,Replay,Invalid }
public sealed record LocalBurningFatigueCommand(byte[] Payload) : SessionCommand;
public sealed record LocalBurningFatigueOutcome(LocalBurningFatigueStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,bool Enabled,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public long ChargedGold {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is {} assets?[Account,assets]:[];
}

public static class LocalBurningFatigueRules
{
    public const string ReceiptKey="burning-fatigue:enabled";
    public const string ReceiptInput="event:115:open",ReceiptResult="enabled";
    public static bool IsOpenRequest(ReadOnlySpan<byte> payload)=>
        payload.Length==8&&payload[0]==1&&payload[1..].IndexOfAnyExcept((byte)0)<0;
    public static bool IsEnabled(LocalAssetsSnapshot? assets)=>assets?.Receipts.ContainsKey(ReceiptKey)==true;
}

public sealed class LocalBurningFatigueExecutor(ILocalAssetsStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalBurningFatigueCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(account.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))
            return new("LocalBurningFatigue",new LocalBurningFatigueOutcome(LocalBurningFatigueStatus.Invalid,account,assets,
                LocalBurningFatigueRules.IsEnabled(assets),Reason:"No current selected character"));
        if(!LocalBurningFatigueRules.IsOpenRequest(request.Payload))
            return new("LocalBurningFatigue",new LocalBurningFatigueOutcome(LocalBurningFatigueStatus.Invalid,account,assets,
                LocalBurningFatigueRules.IsEnabled(assets),Reason:"Unsupported burning-fatigue payload"));
        try
        {
        if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            if(LocalBurningFatigueRules.IsEnabled(assets))
                return new("LocalBurningFatigue",new LocalBurningFatigueOutcome(LocalBurningFatigueStatus.Replay,account,assets,true));
            var receipt=new LocalRewardReceipt(LocalBurningFatigueRules.ReceiptKey,LocalBurningFatigueRules.ReceiptInput,
                LocalBurningFatigueRules.ReceiptResult);
            var nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),receipt);
            var nextCharacter=character with {Revision=checked(character.Revision+1)};
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
                var outcome=new LocalBurningFatigueOutcome(LocalBurningFatigueStatus.Changed,write.ProposedAccount,
                    write.ProposedAssets,true,true){ChargedGold=assets.Gold-write.ProposedAssets.Gold};
                return new("LocalBurningFatigue",Prepared:new Prepared(write,outcome));
            }
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException ex)
        {
            return new("LocalBurningFatigue",new LocalBurningFatigueOutcome(LocalBurningFatigueStatus.Invalid,account,assets,
                LocalBurningFatigueRules.IsEnabled(assets),Reason:ex.Message));
        }
    }
    private sealed class Prepared(IPreparedLocalAssetsWrite write,LocalBurningFatigueOutcome success):IPreparedCommandEffect
    {
        public CommandEffect Success {get;}=new("LocalBurningFatigue",success);
        public CommandEffect? Commit()
        {
            try{write.Commit();return null;}
            catch(LocalEntryPersistenceException){write.Dispose();return new("LocalBurningFatigue",
                new LocalBurningFatigueOutcome(LocalBurningFatigueStatus.Invalid,success.Account,success.Assets,
                    success.Enabled,Reason:"Commit rolled back"));}
        }
        public void Dispose()=>write.Dispose();
    }
}
