using System.Collections.Immutable;

namespace Serve100.Game;

// EV115. The 37.9.13.0 HUD writes 1 at RVA 0356F1AC and 0 at 0356F20A.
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
    private const string TogglePrefix="burning-fatigue:toggle:";
    public static bool IsToggleRequest(ReadOnlySpan<byte> payload)=>
        payload.Length==8&&payload[0]<=1&&payload[1..].IndexOfAnyExcept((byte)0)<0;
    public static bool IsOpenRequest(ReadOnlySpan<byte> payload)=>IsToggleRequest(payload)&&payload[0]==1;
    public static bool IsEnabled(LocalAssetsSnapshot? assets)
    {
        if(assets is null||!assets.Receipts.ContainsKey(ReceiptKey))return false;
        var last=assets.Receipts.Values.Where(r=>r.Key.StartsWith(TogglePrefix,StringComparison.Ordinal)).MaxBy(r=>r.Revision);
        return last==null||last.Result==ReceiptResult;
    }
    internal static LocalRewardReceipt Toggle(LocalAssetsSnapshot assets,bool enabled)
        =>new(assets.Receipts.ContainsKey(ReceiptKey)?TogglePrefix+assets.Revision:ReceiptKey,
            enabled?ReceiptInput:"event:115:close",enabled?ReceiptResult:"disabled");

    // etc/burningfatiguebanarea.etc: [burning event off town] and [burning event off dungeon].
    public static bool AllowedTown(LocalCharacter character)=>character is not {Town:40,Area:8};
    public static bool Active(LocalCharacter character,LocalAssetsSnapshot assets,LocalDungeonDefinition dungeon)
        =>LocalFestivalCalendar.Active(115)&&AllowedTown(character)&&dungeon.Id is not (>=100000531 and <=100000539)
            &&!dungeon.DisableExperience&&!dungeon.EventDungeon&&!dungeon.DedicatedDropsOnly
            &&(dungeon.EntryFatigueCost!=0||dungeon.RoomFatigueCost!=0)&&IsEnabled(assets);
    public static ushort Cost(LocalDungeonState run,ushort cost)=>run.BurningFatigue?(ushort)Math.Min(ushort.MaxValue,2*cost):cost;
    public static uint Experience(LocalDungeonState run,uint amount)=>run.BurningFatigue?(uint)Math.Min(uint.MaxValue,2UL*amount):amount;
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
        if(!LocalBurningFatigueRules.IsToggleRequest(request.Payload)||!LocalFestivalCalendar.Active(115)
            ||!LocalBurningFatigueRules.AllowedTown(character)
            ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting)})
            return new("LocalBurningFatigue",new LocalBurningFatigueOutcome(LocalBurningFatigueStatus.Invalid,account,assets,
                LocalBurningFatigueRules.IsEnabled(assets),Reason:"Unsupported burning-fatigue payload"));
        try
        {
            if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
            LocalAssetsRules.Validate(assets,account);
            bool enabled=request.Payload[0]==1;
            if(LocalBurningFatigueRules.IsEnabled(assets)==enabled)
                return new("LocalBurningFatigue",new LocalBurningFatigueOutcome(LocalBurningFatigueStatus.Replay,account,assets,enabled));
            var receipt=LocalBurningFatigueRules.Toggle(assets,enabled);
            var nextAssets=LocalAssetMutations.PlanChange(account,assets,[],[],new(),receipt);
            var nextCharacter=character with {Revision=checked(character.Revision+1)};
            var write=await store.PrepareGameplayChangeAsync(account,assets,nextCharacter,nextAssets,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,assets,nextCharacter,nextAssets);
                var outcome=new LocalBurningFatigueOutcome(LocalBurningFatigueStatus.Changed,write.ProposedAccount,
                    write.ProposedAssets,enabled,true){ChargedGold=assets.Gold-write.ProposedAssets.Gold};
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
