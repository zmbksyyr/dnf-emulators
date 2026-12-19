using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalDailyAttendanceStatus { Changed,Replay,Invalid }
public sealed record LocalDailyAttendanceCommand : SessionCommand;
public sealed record LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,bool Apply=false,string? Reason=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply&&Assets is {} assets?[Account,assets]:[];
}

public static class LocalDailyAttendanceRules
{
    public const string FirstDayKey="daily-attendance-again:first-day";
    public static bool FirstDayClaimed(LocalAssetsSnapshot? assets)
        =>assets?.Receipts.ContainsKey(FirstDayKey)==true;
    public static LocalRewardReceipt FirstDayReceipt()
        =>new(FirstDayKey,"event:2586:first-day","claimed");
}

/// <summary>
/// Event 2586 first-day receipt only. The observed close has no inventory or
/// wallet delta; S0/2047 is projected from this durable receipt by Host.
/// </summary>
public sealed class LocalDailyAttendanceExecutor(ILocalAssetsStore store,ICommandExecutor inner):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDailyAttendanceCommand)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        LocalAssetsSnapshot? assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        if(account.Selected is not {} character||!LocalEntryRules.Owns(account,context.SessionId))
            return new("LocalDailyAttendance",new LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus.Invalid,account,assets,
                Reason:"No current selected character"));
        if(assets is null||!assets.Current(account))assets=await store.ReadAssetsAsync(account,token);
        LocalAssetsRules.Validate(assets,account);
        if(LocalDailyAttendanceRules.FirstDayClaimed(assets))
            return new("LocalDailyAttendance",new LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus.Replay,account,assets));
        try
        {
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
        catch(InvalidDataException ex)
        {
            return new("LocalDailyAttendance",new LocalDailyAttendanceOutcome(LocalDailyAttendanceStatus.Invalid,account,assets,Reason:ex.Message));
        }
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
