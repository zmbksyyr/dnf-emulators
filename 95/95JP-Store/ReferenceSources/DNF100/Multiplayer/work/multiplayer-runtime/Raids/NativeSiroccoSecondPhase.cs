using System.Collections.Immutable;

namespace Dnf100.Multiplayer.Raids;

internal sealed record NativeSiroccoSecondPreparation(int FirstPhaseSeconds,int Seconds,int MovieSeconds,int BreakSeconds,
    ImmutableArray<int> RequiredFirstClears,ImmutableArray<(int Dungeon,RaidDungeonState State,int Squads)> States,
    ImmutableArray<NativeRaidLayout> OpenRooms,ImmutableArray<(uint Symbol,uint Value)> Symbols,
    SiroccoSecondOpening100 Opening,ImmutableArray<NativeRaidLayout> NextRooms,ImmutableArray<NativeRaidLayout> FinalRooms);

internal sealed record SiroccoRouteClear100(Guid World,int Dungeon,int Map,byte Squad,ushort[] Actors);

internal sealed class NativeSiroccoSecondPhase(NativeRaidEntryReceipt receipt,NativeRaidEntryStore entries,
    NativeSiroccoSecondPreparation plan)
{
    internal NativeSiroccoSecondPreparation Plan {get;}=plan;
    internal SiroccoConsciousnessBattle100 Consciousness {get;}=new(plan.Opening.Consciousness);
    internal SiroccoFinalBattle100 Final {get;}=new(plan.Opening.Final);
    private readonly Dictionary<int,Guid> openingRuns=[];
    private readonly HashSet<int> openingClears=[];
    private readonly Dictionary<Guid,SiroccoRouteClear100> firstClears=[],secondClears=[];
    private bool OpeningCleared=>openingClears.Count==Plan.Opening.Dungeons.Length;
    internal DateTimeOffset? StartedAt {get;private set;}
    internal bool Ready {get;private set;}
    internal void Prepare()=>Ready=true;

    internal void CreditClear(int dungeon,int map,Guid world,byte squad,IEnumerable<ushort> actors)
    {
        ushort[] actual=actors.Order().ToArray();
        var paid=receipt.Battle.Seats.Select(seat=>seat.Actor).ToHashSet();
        if(world==Guid.Empty||dungeon<=0||map<=0||actual.Length is <1 or >4||actual.Distinct().Count()!=actual.Length||!paid.IsSupersetOf(actual))
            throw new InvalidDataException("Sirocco route clear no longer owns the paid squad");
        var ledger=StartedAt is null?firstClears:secondClears;
        if(ledger.TryGetValue(world,out var existing))
        {
            if(existing.Dungeon!=dungeon||existing.Map!=map||existing.Squad!=squad||!existing.Actors.SequenceEqual(actual))
                throw new InvalidDataException("Sirocco route clear changed its room or participants");
            return;
        }
        ledger.Add(world,new(world,dungeon,map,squad,actual));
    }

    internal Task<bool> RecordFirstClear(SiroccoPhaseOneClear100 clear,CancellationToken token)=>
        entries.RecordSiroccoFirstClear(receipt,clear,Plan,firstClears.Values.OrderBy(row=>row.World).ToArray(),token);

    internal Task<bool> RecordFinalClear(int dungeon,int map,Guid world,ushort controller,CancellationToken token)=>
        entries.RecordSiroccoFinalClear(receipt,Plan,dungeon,map,world,controller,secondClears.Values.OrderBy(row=>row.World).ToArray(),token);

    internal async Task<bool> Start(SiroccoPhaseOneClear100 clear,CancellationToken token)
    {
        if(!Ready||StartedAt is not null)return false;
        StartedAt=await entries.StartSiroccoSecondPhase(receipt,clear,Plan,firstClears.Values.OrderBy(row=>row.World).ToArray(),token);
        return StartedAt is not null;
    }

    internal bool TrySelect(int dungeon,out NativeRaidLayout? layout,out int limit)
    {
        layout=SelectLayout(dungeon);
        limit=layout is null?0:Plan.States.Single(row=>row.Dungeon==dungeon).Squads;
        return layout is not null;
    }

    private NativeRaidLayout? SelectLayout(int dungeon)
    {
        if(StartedAt is null)return null;
        if(Consciousness.Advanced)return Final.CanSelect(dungeon)?Plan.FinalRooms.Single(row=>row.Dungeon==dungeon):null;
        if(OpeningCleared)return Consciousness.CanSelect(dungeon)?Plan.NextRooms.Single(row=>row.Dungeon==dungeon):null;
        return openingClears.Contains(dungeon)?null:Plan.OpenRooms.SingleOrDefault(row=>row.Dungeon==dungeon);
    }

    internal bool Enter(int dungeon,Guid run)
    {
        if(run==Guid.Empty||SelectLayout(dungeon) is null)return false;
        if(!OpeningCleared)return openingRuns.TryAdd(dungeon,run);
        return Consciousness.Enter(dungeon,run);
    }

    private bool OwnsOpening(int dungeon,Guid run)=>run!=Guid.Empty&&openingRuns.GetValueOrDefault(dungeon)==run;
    internal bool OwnsCombat(int dungeon,Guid run)=>OwnsOpening(dungeon,run)||Consciousness.Owns(dungeon,run);

    internal void RetireOpening(int dungeon,Guid run)
    {
        if(OwnsOpening(dungeon,run))openingRuns.Remove(dungeon);
    }

    internal LateRaidBoardChanges100? CompleteOpening(int dungeon,Guid run)
    {
        if(!OwnsOpening(dungeon,run))return null;
        openingRuns.Remove(dungeon);
        openingClears.Add(dungeon);
        var effects=new LateRaidBoardChanges100();
        effects.Board.Add((dungeon,RaidDungeonState.Clear));
        if(OpeningCleared)
        {
            Consciousness.Begin();
            effects.Symbols.Add((Plan.Opening.Floor,5));
            effects.Board.AddRange(Plan.Opening.NextBoard);
        }
        return effects;
    }
}
