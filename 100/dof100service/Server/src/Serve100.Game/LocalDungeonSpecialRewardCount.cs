using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalDungeonSpecialRewardCountCommand : SessionCommand;
public sealed record LocalDungeonSpecialRewardCountOutcome(long Day,byte Used,byte Limit) : IModuleOutcome
{
    public byte Remaining=>checked((byte)Math.Max(0,Limit-Used));
    public string Status=>"Current";
    public ImmutableArray<IModuleState> StateChanges=>[];
}

/// <summary>Read-only projection of the same committed free-card receipts, never another counter owner.</summary>
public sealed class LocalDungeonSpecialRewardCountExecutor(ILocalAssetsStore store,
    ILocalDungeonSpecialRewardCatalog catalog,ICommandExecutor inner,TimeProvider? timeProvider=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDungeonSpecialRewardCountCommand)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is null||!LocalEntryRules.Owns(account,context.SessionId)
            ||account.Selected is not {Gameplay.Initialized:true})throw new LocalEntryLeaseException();
        byte limit=catalog.GhentDailyLimit;
        // A resource catalog without an admitted Ghent definition has no projection.
        if(limit==0)return new("LocalDungeonSpecialRewardCount",new LocalDungeonSpecialRewardCountOutcome(0,0,0));
        if(limit>32)throw new InvalidDataException("Ghent count exceeds its supported daily limit");
        var assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
        LocalAssetsRules.Validate(assets,account);
        long day=LocalProgressionRules.DayKey(_time.GetUtcNow());
        byte used=LocalDungeonSpecialRewardRules.Used(assets,day);
        limit=LocalDungeonSpecialRewardCredits.Limit(assets,day,limit);
        return new("LocalDungeonSpecialRewardCount",new LocalDungeonSpecialRewardCountOutcome(day,used,limit));
    }
}
