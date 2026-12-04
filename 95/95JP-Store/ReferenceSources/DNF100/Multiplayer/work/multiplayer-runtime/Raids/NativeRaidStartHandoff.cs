using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

internal sealed record NativePreyLaunch(NativeRaidEntryReceipt Receipt,NativePreyPreparation Preparation,PreySharedEncounters100 Encounters,
    PreyBoardingMap100 Ship,PreyRaidDefinition100 Definition,PreyFlightProjection100 Flight)
{
    private readonly long timestamp=TimeProvider.System.GetTimestamp();
    private readonly DateTimeOffset observed=TimeProvider.System.GetUtcNow();
    internal DateTimeOffset Now=>observed+TimeProvider.System.GetElapsedTime(timestamp);
}

internal sealed record NativeLateRaidPreparation(RaidBattleCamp100 Scene,int StartDelay,int PhaseSeconds,
    ImmutableArray<(int Dungeon,RaidDungeonState State,int Squads)> InitialStates,ImmutableArray<NativeRaidLayout> InitialRooms,
    ImmutableArray<(uint Symbol,uint Value)> InitialSymbols,ImmutableArray<(uint Symbol,uint Value)> SecondSymbols=default,
    SiroccoOpeningGates100? SiroccoOpening=null,ImmutableArray<NativeRaidLayout> SiroccoNextRooms=default,
    ImmutableArray<NativeRaidLayout> SiroccoTrialRooms=default,NativeSiroccoSecondPreparation? SiroccoSecond=null)
{
    internal RaidWaitingRoom Camp=>Scene.Room;
}
internal sealed record NativeRaidLaunch(NativeRaidEntryReceipt Receipt,NativePreyLaunch? Prey,NativeLateRaidPreparation? Late,
    DateTimeOffset? PhaseStarted=null,NativeOzmaFirstPhase? OzmaFirstPhase=null,
    SiroccoOpeningBattle100? Sirocco=null,NativeSiroccoSecondPhase? SiroccoSecond=null,NativeSiroccoHardRaid100? SiroccoHard=null)
{
    internal SiroccoGateBattle100? SiroccoGates=>Sirocco??SiroccoHard?.GateOrder;
}

internal sealed record NativeOzmaBidding(NativeRaidBiddingEscrow Escrow,OzmaBiddingRules Rules,int FeeBasisPoints,int[] CarryLimits);

// Verifies the native release barrier used by the raid transaction. The
// listener must also have a ready combat provider before committing entry.
internal sealed class NativeRaidStartHandoff(NativeGoldTradeStore owners,RaidClient100Definition raid,RaidCampRoute100 camp,
    NativeRaidEntryStore? entries=null,NativeTradeItemCatalog? catalog=null,NativeOzmaBattleLedger? ozmaLedger=null,
    NativeOzmaBidding? bidding=null,bool enableSiroccoHard=false)
{
    internal NativeGoldTradeStore Owners {get;}=owners;
    internal RaidClient100Definition Raid {get;}=raid;
    internal RaidCampRoute100 Camp {get;}=camp;
    internal int RejoinSeconds=>Raid.Channel switch
    {
        67=>catalog?.ReadSiroccoStart().RejoinSeconds??0,
        76=>catalog?.ReadOzmaRaid().RejoinSeconds??0,
        _=>0
    };
    internal NativeOzmaBidding? Bidding {get;}=bidding;
    internal NativeRaidEntryStore? RaidRewardSettlement=>Raid.Channel is 67 or 76?entries:null;
    private readonly ImmutableDictionary<int,NativeRaidLayout>? layouts=raid.Prey?catalog?.ReadPreyCombatLayouts():null;
    private readonly PreyRaidDefinition100? definition=raid.Prey?catalog?.ReadPreyRaid():null;
    private readonly PreyBoardingMap100? ship=raid.Prey?catalog?.ReadPreyBoarding():null;
    private readonly PreyFlightProjection100? flight=raid.Prey?catalog?.ReadPreyNavigation():null;
    private readonly NativeLateRaidPreparation? late=raid.Channel is 67 or 76?catalog?.PrepareLateRaid(raid.Channel):null;
    private readonly NativeLateRaidPreparation? hardLate=enableSiroccoHard&&raid==RaidClient100Definition.Sirocco&&
        entries is not null?catalog?.PrepareSiroccoHard():null;
    internal RaidBattleCamp100? WaitingRoom=>late?.Scene;

    internal bool Supports(RaidClient100Definition definition)=>Raid==definition||definition.IsHardSirocco&&hardLate is not null;
    internal int MinimumMembers(RaidClient100Definition definition)=>entries?.MinimumMembers(definition)??1;

    internal async Task<bool> ConfirmReleased(IReadOnlyList<NativeRaidPreparedSeat> roster,CancellationToken token)
    {
        var leases=await Task.WhenAll(roster.Select(seat=>Owners.CaptureReleasedSelection(seat.Owner.Connection,seat.Owner.Selection,token)));
        return leases.All(lease=>lease is not null);
    }

    internal async Task<NativeRaidLaunch?> Commit(RaidClient100Definition requested,Guid instance,Guid battle,
        IReadOnlyList<NativeRaidPreparedSeat> seats,CancellationToken token)
    {
        var preparation=requested.IsHardSirocco?hardLate:late;
        var waiting=definition?.Camp??preparation?.Camp;
        if(!Supports(requested)||entries is null||waiting is null)return null;
        var reservation=new NativeRaidStartReservation(instance,battle,waiting,DateTimeOffset.UtcNow.AddSeconds(10),
            seats.ToImmutableArray(),requested.IsHardSirocco);
        var result=await entries.CommitPrepared(requested,reservation,seats.Select(seat=>seat.Owner).ToArray(),token);
        if(result is null)return null;
        if(preparation is not null)
        {
            var phaseStarted=await entries.ReadFirstPhaseStart(result,token)??throw new InvalidDataException("Paid raid admission has no phase clock");
            var ozma=Raid.Channel==76&&ozmaLedger is not null&&catalog is not null?
                new NativeOzmaFirstPhase(result,ozmaLedger,catalog.ReadOzmaRaid(),catalog.ReadLateRaidCombatLayouts(76)):null;
            var hard=requested.IsHardSirocco&&catalog is not null?
                new NativeSiroccoHardRaid100(result,catalog.ReadSiroccoHardCombat(),catalog.ReadLateRaidCombatLayouts(67),entries,catalog.ReadSiroccoStart()):null;
            return new(result,null,preparation,phaseStarted,ozma,preparation.SiroccoOpening is {} gates?new(gates):null,
                preparation.SiroccoSecond is {} second?new(result,entries,second):null,hard);
        }
        if(layouts is null||definition is null||ship is null||flight is null)
            throw new InvalidDataException("Raid allocation omitted its compiled preparation");
        var prepared=await entries.ReadPreyPreparation(instance,battle,token)??throw new InvalidDataException("Paid Prey admission has no durable preparation");
        return new(result,new(result,prepared,new(result,prepared,definition,layouts),ship,definition,flight),null);
    }

    internal static bool MatchesReload(NativeTradeInventorySnapshot before,NativeTradeInventorySnapshot after,NativeRaidTicketDebit? debit,int template)
    {
        if(debit is null)return before.Same(after);
        if(!before.Ready||!after.Ready||before.Expansion!=after.Expansion)return false;
        var old=before.Rows.ToDictionary();var current=after.Rows.ToDictionary();
        if(!old.Remove((ushort)debit.Slot,out var original)||!Ticket(original,debit.Before))return false;
        if(debit.After>0)
        {
            if(!current.Remove((ushort)debit.Slot,out var replacement)||!Ticket(replacement,debit.After)||
               !original.AsSpan(0,6).SequenceEqual(replacement.AsSpan(0,6))||!original.AsSpan(10).SequenceEqual(replacement.AsSpan(10)))return false;
        }
        return old.Count==current.Count&&old.All(row=>current.TryGetValue(row.Key,out var seen)&&row.Value.AsSpan().SequenceEqual(seen));

        bool Ticket(byte[] row,int count)=>BinaryPrimitives.ReadInt32LittleEndian(row.AsSpan(2))==template&&
            BinaryPrimitives.ReadInt32LittleEndian(row.AsSpan(6))==count;
    }
}
