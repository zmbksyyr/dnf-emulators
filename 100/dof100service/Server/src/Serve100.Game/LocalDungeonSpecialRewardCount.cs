using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalDungeonSpecialRewardCountCommand : SessionCommand;
public sealed record LocalDungeonSpecialRewardCountRow(uint Dungeon,byte Used,byte Limit)
{
    public byte Remaining=>checked((byte)Math.Max(0,Limit-Used));
}
public sealed record LocalDungeonSpecialRewardCountOutcome(long Day,byte Used,byte Limit) : IModuleOutcome
{
    public ImmutableArray<LocalDungeonSpecialRewardCountRow> Rows {get;init;}=[];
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
        var limits=catalog.DailyLimits;
        if(limits.IsEmpty)return new("LocalDungeonSpecialRewardCount",new LocalDungeonSpecialRewardCountOutcome(0,0,0));
        if(limits.Length>LocalDungeonSpecialRewardRules.MaximumCounterDungeons||limits.Select(row=>row.Dungeon).Distinct().Count()!=limits.Length
            ||limits.Any(row=>!LocalDungeonSpecialRewardRules.Supported(row.Dungeon)
                ||LocalDungeonSpecialRewardRules.CounterDungeon(row.Dungeon)!=row.Dungeon||row.Limit is 0 or >32))
            throw new InvalidDataException("Special count lacks its bounded prepared dungeon limits");
        var assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
        LocalAssetsRules.Validate(assets,account);
        long day=LocalProgressionRules.DayKey(_time.GetUtcNow());
        var rows=limits.OrderBy(row=>row.Dungeon).Select(row=>new LocalDungeonSpecialRewardCountRow(row.Dungeon,
            LocalDungeonSpecialRewardRules.Used(assets,day,row.Dungeon),
            LocalDungeonSpecialRewardCredits.Limit(assets,day,row.Limit,row.Dungeon))).ToImmutableArray();
        var first=rows[0];
        return new("LocalDungeonSpecialRewardCount",new LocalDungeonSpecialRewardCountOutcome(day,first.Used,first.Limit){Rows=rows});
    }
}
