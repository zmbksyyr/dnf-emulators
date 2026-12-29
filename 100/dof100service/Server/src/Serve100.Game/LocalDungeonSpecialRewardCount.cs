using System.Collections.Immutable;

namespace Serve100.Game;

// A receipt prefix is the admission or claim itself. Restoration tickets
// cancel one use. Count all enabled periods in the same walk of the keys.
internal sealed class LocalReceiptCount(string prefix,string? ticket=null,string? sharedTicket=null)
{
    private int _count;
    public int Used=>Math.Max(0,_count);
    public byte Bounded(byte limit=byte.MaxValue)=>(byte)Math.Clamp(_count,0,limit);
    public void Observe(string key,string? ticketKey=null)
    {
        if(key.StartsWith(prefix,StringComparison.Ordinal))_count++;
        ticketKey??=key;
        if(ticket is not null&&ticketKey.StartsWith(ticket,StringComparison.Ordinal)
            ||sharedTicket is not null&&ticketKey.StartsWith(sharedTicket,StringComparison.Ordinal))_count--;
    }
}

public sealed record LocalDungeonSpecialRewardCountCommand(bool Selecting=false,int EntryGate=0) : SessionCommand;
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
    public LocalExileCounts? ExileEntries {get;init;}
    public ImmutableArray<(uint Dungeon,byte Daily,byte Weekly)> EntryRemaining {get;init;}=[];
    public byte Remaining=>checked((byte)Math.Max(0,Limit-Used));
    public string Status=>"Current";
    // C4 has already read and validated these assets in the selected lease.
    // Keep this selection alive for the ensuing town/battle-pass projections.
    internal LocalAssetsSnapshot? Selection {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Selection is null?[]:[Selection];
}

/// <summary>Read-only projection of the same committed free-card receipts, never another counter owner.</summary>
public sealed class LocalDungeonSpecialRewardCountExecutor(ILocalAssetsStore store,
    ILocalDungeonSpecialRewardCatalog catalog,ICommandExecutor inner,TimeProvider? timeProvider=null,
    ILocalOculusRewardCatalog? oculusRewards=null,LocalExileRules? exile=null,LocalBlackCrowRules? blackCrow=null) : ICommandExecutor
{
    private readonly TimeProvider _time=timeProvider??TimeProvider.System;
    private readonly LocalExileMode[] _finals=exile?.Modes.Values.Where(mode=>mode.Rewards is not null)
        .OrderBy(mode=>mode.Nodes[4].Id).ToArray()??[];
    private readonly LocalExileMode[] _exileEntries=exile?.Modes.Values.OrderBy(m=>m.Mode).DistinctBy(m=>m.CountDungeon).ToArray()??[];
    // Only the last display for this executor. Never retain the C4 inventory or an old ledger.
    private sealed record Display(WeakReference<LocalAccountSnapshot> Account,WeakReference<LocalAssetsSnapshot> Assets,
        LocalOculusPeriods Period,bool Oculus,ImmutableArray<LocalDungeonSpecialRewardLimit> Limits,
        ImmutableArray<LocalOculusRewardPrepared> Weekly,(int Daily,int Weekly)? HopeUsed,LocalDungeonSpecialRewardCountOutcome Counts);
    private Display? _last;

    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalDungeonSpecialRewardCountCommand request)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>();
        if(account is null||!LocalEntryRules.Owns(account,context.SessionId)
            ||account.Selected is not {Gameplay.Initialized:true})throw new LocalEntryLeaseException();
        var limits=catalog.DailyLimits;
        bool oculus=context.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus;
        var weekly=oculus?oculusRewards?.Prepared??[]:[];
        bool hope=LocalOperationHope.Allowed(account.Selected);
        if(limits.IsEmpty&&weekly.IsEmpty&&!oculus&&_finals.Length==0&&blackCrow is null&&!hope&&request.EntryGate==0)
            return new("LocalDungeonSpecialRewardCount",new LocalDungeonSpecialRewardCountOutcome(0,0,0));
        if(limits.Length>LocalDungeonSpecialRewardRules.MaximumCounterDungeons||limits.Select(row=>row.Dungeon).Distinct().Count()!=limits.Length
            ||limits.Any(row=>!LocalDungeonSpecialRewardRules.Supported(row.Dungeon)
                ||LocalDungeonSpecialRewardRules.CounterDungeon(row.Dungeon)!=row.Dungeon||row.Limit is 0 or >32))
            throw new InvalidDataException("Special count lacks its bounded prepared dungeon limits");
        if(!weekly.IsEmpty&&(weekly.Length!=3||weekly.Select(row=>row.DungeonId).Distinct().Count()!=3
            ||weekly.Any(row=>!LocalOculusRewardRules.Supported(row.DungeonId)
                ||row.CounterDungeonId!=LocalOculusRewardRules.Normal||row.Limit!=1||row.CycleRaw!=1)))
            throw new InvalidDataException("Oculus display count lacks its complete shared weekly resource limits");
        // Entry and room-load counters need only the current ledger. Selection also
        // publishes the inventory, so it still obtains a complete durable snapshot.
        var published=context.Snapshot.Get<LocalAssetsSnapshot>();
        bool current=!request.Selecting&&published is not null&&await store.ReceiptsCurrentAsync(account,published,token);
        var assets=current?published!:await store.ReadAssetsAsync(account,token);
        token.ThrowIfCancellationRequested();
        var now=_time.GetUtcNow();
        var period=oculus||blackCrow is not null||_finals.Length!=0||hope
            ?LocalOculusEntryRules.Periods(now):new LocalOculusPeriods(LocalProgressionRules.DayKey(now),0);
        // Exact immutable snapshots bind the selected lease, revisions, inventory and receipt dictionary.
        // Even on a hit the store has just checked the durable lease and receipt stamp.
        if(request.EntryGate!=193&&current&&_last is {} saved&&saved.Period==period&&saved.Oculus==oculus&&saved.HopeUsed.HasValue==hope
            &&saved.Account.TryGetTarget(out var owner)&&ReferenceEquals(owner,account)
            &&saved.Assets.TryGetTarget(out var source)&&ReferenceEquals(source,assets)
            &&saved.Limits.SequenceEqual(limits)&&saved.Weekly.SequenceEqual(weekly))
            return Project(saved.Counts,saved.HopeUsed);
        LocalAssetsRules.Validate(assets,account);
        long day=period.Day;
        var rows=limits.OrderBy(row=>row.Dungeon).Select(row=>
            LocalDungeonSpecialRewardCredits.Read(assets,day,row.Limit,row.Dungeon)).ToImmutableArray();
        LocalOculusEntryCounts entries=default;
        byte used=weekly.IsEmpty?(byte)0:LocalOculusRewardEntitlements.Used(assets,now,out entries);
        if(oculus&&weekly.IsEmpty)entries=LocalOculusEntryRules.Read(assets,now);
        var oculusRows=weekly.OrderBy(row=>row.DungeonId).Select(row=>new LocalDungeonSpecialRewardCountRow(row.DungeonId,used,LocalOculusRewardEntitlements.WeeklyLimit)).ToImmutableArray();
        var first=rows.IsEmpty?new LocalDungeonSpecialRewardCountRow(0,0,0):rows[0];
        byte crowUsed=0,exileUsed=0;
        (int Daily,int Weekly)? hopeUsed=null;
        if(blackCrow is not null||_finals.Length!=0||hope)
        {
            var crow=blackCrow is null?null:LocalBlackCrowCounts.Cards(period.Week);
            var exileCards=_finals.Length==0?null:LocalExileRewardRules.Cards(period.Week);
            var (daily,weeklyEntries)=LocalHopeAdmission.Counters(period);
            foreach(var (key,receipt) in assets.Receipts)
            {
                crow?.Observe(key,receipt.Key);
                exileCards?.Observe(key);
                if(hope){daily.Observe(key);weeklyEntries.Observe(key);}
            }
            crowUsed=crow?.Bounded(LocalBlackCrowCounts.RewardLimit)??0;
            exileUsed=exileCards?.Bounded()??0;
            if(hope)hopeUsed=(daily.Used,weeklyEntries.Used);
        }
        var counts=new LocalDungeonSpecialRewardCountOutcome(day,first.Used,first.Limit)
            {ExileRows=_finals.Select(mode=>new LocalDungeonSpecialRewardCountRow(mode.Nodes[4].Id,
                exileUsed,mode.Rewards!.CardLimit)).ToImmutableArray(),
             BlackCrowRows=blackCrow is null?[]:LocalBlackCrowCounts.Dungeons.Select(id=>
                new LocalDungeonSpecialRewardCountRow(id,crowUsed,LocalBlackCrowCounts.RewardLimit)).ToImmutableArray(),
             Rows=rows,OculusRows=oculusRows,OculusEntryCounts=oculus?entries:null};
        _last=new(new(account),new(assets),period,oculus,limits,weekly,hopeUsed,counts);
        if(request.EntryGate==193&&LocalCountedDungeon.Eligible(193,LocalCountedDungeon.Revelation,account.Selected,false))
        {
            var usage=LocalRevelationUsage.Read(assets,await store.ReadAbaddonHistoryAsync(account,token),LocalOculusEntryRules.Periods(now));
            const uint id=LocalCountedDungeon.Revelation;
            const int daily=LocalRevelationUsage.DailyLimit,weeklyLimit=LocalRevelationUsage.WeeklyLimit;
            byte Left(int limit,int spent)=>(byte)(LocalPlayPolicy.Current.UnlimitedEntries?limit:Math.Clamp(limit-spent,0,limit));
            counts=counts with
            {
                EntryRemaining=[(id,Left(daily,usage.Daily),Left(weeklyLimit,usage.Weekly))],
                Rows=rows.Add(new(id,(byte)Math.Clamp(usage.Rewards,0,weeklyLimit),weeklyLimit))
            };
        }
        return Project(counts,hopeUsed);

        // The operator can change unlimited entry at any time without touching a receipt.
        CommandEffect Project(LocalDungeonSpecialRewardCountOutcome value,(int Daily,int Weekly)? attempts)
        {
            // 招募区入城和换日重读当前周期的真实入场账。翻牌奖励次数与入场次数分开。
            switch(request.EntryGate)
            {
                case LocalEvildomWarRules.Gate:
                    var war=LocalEvildomWarAdmission.Read(assets,now);
                    value=value with {EntryRemaining=[(LocalEvildomWarRules.CountDungeon,war.Daily,war.Weekly)]};
                    break;
                case LocalBlackCrowRules.Gate when blackCrow is not null:
                    var crow=LocalBlackCrowCounts.Read(assets,now);
                    value=value with {EntryRemaining=[..LocalBlackCrowCounts.Dungeons.Select(id=>(id,crow.DailyRemaining,crow.WeeklyRemaining))]};
                    break;
                case LocalExileRules.Gate when _exileEntries.Length!=0:
                    var exileUsed=LocalExileCounts.Read(assets,now);
                    if(LocalPlayPolicy.Current.UnlimitedEntries)exileUsed=exileUsed with {DailyUsed=0,WeeklyUsed=0};
                    value=value with {ExileEntries=exileUsed,EntryRemaining=[.._exileEntries.Select(m=>(m.CountDungeon,
                        (byte)Math.Max(0,m.Entry.Daily-exileUsed.DailyUsed),(byte)Math.Max(0,m.Entry.Weekly-exileUsed.WeeklyUsed)))]};
                    break;
            }
            return new("LocalDungeonSpecialRewardCount",value with
            {
                Selection=request.Selecting&&account.Phase==LocalEntryPhase.Selected?assets:null,
                HopeRemaining=attempts is {} usedCount?LocalHopeAdmission.Remaining(usedCount.Daily,usedCount.Weekly):null
            });
        }
    }
}
