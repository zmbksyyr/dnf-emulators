namespace Dnf100.Multiplayer.Raids;

internal sealed class NativeSiroccoHardRaid100(NativeRaidEntryReceipt receipt,SiroccoHardCombatPlan100 plan,
    IReadOnlyDictionary<(int Dungeon,int Maze),NativeRaidLayout> layouts,NativeRaidEntryStore entries,SiroccoRaidStart100 terms)
{
    private readonly List<SiroccoRouteClear100> clears=[];
    internal SiroccoHardBattle100 Battle {get;private set;}=new(plan,1);
    internal SiroccoGateBattle100 GateOrder {get;}=new(plan.GateOrder);
    internal bool FirstClearSaved {get;set;}
    internal bool SecondReady {get;private set;}
    internal DateTimeOffset? SecondStarted {get;private set;}
    internal int MovieSeconds=>terms.MovieSeconds;
    internal int BreakSeconds=>terms.PhaseBreakSeconds;
    internal int SecondPhaseSeconds=>terms.PhaseSeconds[1];
    internal SiroccoHardCombatPlan100 Plan=>plan;
    internal SiroccoRaidPhase100 CurrentPhase=>plan.Phases[SecondStarted is null?0:1].Source;

    internal void PrepareSecond()=>SecondReady=true;

    internal async Task<SiroccoHardChanges100?> StartSecond(CancellationToken token)
    {
        if(!FirstClearSaved||!SecondReady||SecondStarted is not null||
           await entries.StartSiroccoHardSecondPhase(receipt,token) is not {} started)return null;
        SecondStarted=started;
        clears.Clear();
        Battle=new(plan,2);
        return Battle.Initialize(started);
    }

    internal bool TrySelect(int dungeon,out NativeRaidLayout? layout,out int squads)
    {
        var source=CurrentPhase;
        squads=source.SquadLimits.GetValueOrDefault(dungeon);
        layout=squads>0&&Battle.CanEnter(dungeon)?layouts.GetValueOrDefault((dungeon,0)):null;
        return layout is not null;
    }

    internal void Credit(int dungeon,int map,Guid world,byte squad,IEnumerable<ushort> actors)
    {
        ushort[] roster=actors.Order().ToArray();
        var paid=receipt.Battle.Seats.Select(seat=>seat.Actor).ToHashSet();
        var phase=plan.Phases[SecondStarted is null?0:1];
        if(world==Guid.Empty||!phase.Maps.TryGetValue(dungeon,out var maps)||!maps.Contains(map)||
           roster.Length is <1 or >4||roster.Distinct().Count()!=roster.Length||!paid.IsSupersetOf(roster)||clears.Any(row=>row.World==world))
            throw new InvalidDataException("Sirocco hard clear left its original world or paid squad");
        clears.Add(new(world,dungeon,map,squad,roster));
    }

    internal Task<bool> SaveFirstClear(DateTimeOffset at,CancellationToken token)=>
        entries.RecordSiroccoHardFirstClear(receipt,plan.Phases[0],at,clears.ToArray(),token);

    internal Task<bool> SaveFinal(SiroccoHardTerminal100 terminal,CancellationToken token)=>
        entries.RecordSiroccoHardFinal(receipt,terminal,clears.ToArray(),token);
}
