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
    // A separate view of the permanent weekly Oculus claim ledger. These are
    // display rows, not additions to the ordinary daily entitlement catalog.
    public ImmutableArray<LocalDungeonSpecialRewardCountRow> OculusRows {get;init;}=[];
    /// <summary>流放者山脉三张终图，每周翻牌次数共用。</summary>
    public ImmutableArray<LocalDungeonSpecialRewardCountRow> ExileRows {get;init;}=[];
    public ImmutableArray<LocalDungeonSpecialRewardCountRow> BlackCrowRows {get;init;}=[];
    public LocalOculusEntryCounts? OculusEntryCounts {get;init;}
    public (byte Daily,byte Weekly)? HopeRemaining {get;init;}
    public byte Remaining=>checked((byte)Math.Max(0,Limit-Used));
    public string Status=>"Current";
    public ImmutableArray<IModuleState> StateChanges=>[];
}

/// <summary>Read-only projection of the same committed free-card receipts, never another counter owner.</summary>
public sealed class LocalDungeonSpecialRewardCountExecutor(ILocalAssetsStore store,
    ILocalDungeonSpecialRewardCatalog catalog,ICommandExecutor inner,TimeProvider? timeProvider=null,
    ILocalOculusRewardCatalog? oculusRewards=null,LocalExileRules? exile=null,LocalBlackCrowRules? blackCrow=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDungeonSpecialRewardCountCommand)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is null||!LocalEntryRules.Owns(account,context.SessionId)
            ||account.Selected is not {Gameplay.Initialized:true})throw new LocalEntryLeaseException();
        var limits=catalog.DailyLimits;
        bool oculus=context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus;
        var weekly=oculus?oculusRewards?.Prepared??[]:[];
        var finals=exile?.Modes.Values.Where(mode=>mode.Rewards is not null).OrderBy(mode=>mode.Nodes[4].Id).ToArray()??[];
        bool hope=LocalOperationHope.Allowed(account.Selected);
        if(limits.IsEmpty&&weekly.IsEmpty&&!oculus&&finals.Length==0&&blackCrow is null&&!hope)return new("LocalDungeonSpecialRewardCount",new LocalDungeonSpecialRewardCountOutcome(0,0,0));
        if(limits.Length>LocalDungeonSpecialRewardRules.MaximumCounterDungeons||limits.Select(row=>row.Dungeon).Distinct().Count()!=limits.Length
            ||limits.Any(row=>!LocalDungeonSpecialRewardRules.Supported(row.Dungeon)
                ||LocalDungeonSpecialRewardRules.CounterDungeon(row.Dungeon)!=row.Dungeon||row.Limit is 0 or >32))
            throw new InvalidDataException("Special count lacks its bounded prepared dungeon limits");
        if(!weekly.IsEmpty&&(weekly.Length!=3||weekly.Select(row=>row.DungeonId).Distinct().Count()!=3
            ||weekly.Any(row=>!LocalOculusRewardRules.Supported(row.DungeonId)
                ||row.CounterDungeonId!=LocalOculusRewardRules.Normal||row.Limit!=1||row.CycleRaw!=1)))
            throw new InvalidDataException("Oculus display count lacks its complete shared weekly resource limits");
        var assets=await store.ReadAssetsAsync(account,token);token.ThrowIfCancellationRequested();
        LocalAssetsRules.Validate(assets,account);
        var now=_time.GetUtcNow();long day=LocalProgressionRules.DayKey(now);
        var rows=limits.OrderBy(row=>row.Dungeon).Select(row=>new LocalDungeonSpecialRewardCountRow(row.Dungeon,
            LocalDungeonSpecialRewardRules.Used(assets,day,row.Dungeon),
            LocalDungeonSpecialRewardCredits.Limit(assets,day,row.Limit,row.Dungeon))).ToImmutableArray();
        byte used=weekly.IsEmpty?(byte)0:LocalOculusRewardEntitlements.Used(assets,now);
        var oculusRows=weekly.OrderBy(row=>row.DungeonId).Select(row=>new LocalDungeonSpecialRewardCountRow(row.DungeonId,used,row.Limit)).ToImmutableArray();
        var first=rows.IsEmpty?new LocalDungeonSpecialRewardCountRow(0,0,0):rows[0];
        byte crowUsed=blackCrow is null?(byte)0:(byte)(LocalBlackCrowCounts.RewardLimit-LocalBlackCrowCounts.Read(assets,now).RewardRemaining);
        return new("LocalDungeonSpecialRewardCount",new LocalDungeonSpecialRewardCountOutcome(day,first.Used,first.Limit)
            {ExileRows=finals.Select(mode=>new LocalDungeonSpecialRewardCountRow(mode.Nodes[4].Id,
                LocalExileRewardRules.CardUsed(assets,now),mode.Rewards!.CardLimit)).ToImmutableArray(),
             BlackCrowRows=blackCrow is null?[]:LocalBlackCrowCounts.Dungeons.Select(id=>
                new LocalDungeonSpecialRewardCountRow(id,crowUsed,LocalBlackCrowCounts.RewardLimit)).ToImmutableArray(),
             HopeRemaining=hope?LocalHopeAdmission.Remaining(assets,now):null,
             Rows=rows,OculusRows=oculusRows,OculusEntryCounts=oculus?LocalOculusEntryRules.Read(assets,now):null});
    }
}
