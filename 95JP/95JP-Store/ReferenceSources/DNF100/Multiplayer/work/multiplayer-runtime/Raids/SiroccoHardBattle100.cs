using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Dnf100.Multiplayer.Raids;

internal sealed class SiroccoHardChanges100
{
    internal List<(int Dungeon,RaidDungeonState State)> Board {get;}=[];
    internal List<(uint Symbol,uint Value)> Symbols {get;}=[];
    internal List<(LateRaidTimer100 Timer,DateTimeOffset? Ends)> Timers {get;}=[];
    internal List<(int Dungeon,bool Penalized)> Returns {get;}=[];
    internal List<SiroccoHardAction100> Forms {get;}=[];
    internal bool PhaseCleared {get;set;}
    internal SiroccoHardTerminal100? Terminal {get;set;}
    internal Guid[] FinishedCoffinWorlds {get;set;}=[];
}

internal sealed record SiroccoHardCoffinReceipt100(int Dungeon,int Map,Guid Run,Guid World,ushort Controller,uint Damage);
internal sealed record SiroccoHardTerminal100(bool Resonance,uint HealthBefore,SiroccoHardCoffinReceipt100[] Coffins,DateTimeOffset At);

// The caller supplies only events verified against its paid encounter and
// native combat room. PVF conditions and timers remain the authority here.
internal sealed class SiroccoHardBattle100
{
    private sealed record Timer(LateRaidTimer100 Wire,DateTimeOffset Due,RaidDungeonState? Reserved);
    private sealed record CoffinWorld(Guid World,ushort Controller)
    {
        internal uint Damage {get;set;}
    }
    private readonly SiroccoHardCombatPlan100 combat;
    private readonly SiroccoHardPhaseRules100 plan;
    private readonly ImmutableDictionary<int,SiroccoFinalCoffin100> coffins;
    private readonly Dictionary<int,RaidDungeonState> board;
    private readonly Dictionary<int,int> symbols=[];
    private readonly Dictionary<int,Guid> runs=[];
    private readonly Dictionary<int,int> loadedMaps=[];
    private readonly Dictionary<int,CoffinWorld> coffinWorlds=[];
    private readonly Dictionary<(int Kind,int Owner),Timer> timers=[];
    private readonly HashSet<Guid> clearedRuns=[];
    private readonly byte[] formTypes=new byte[3];
    private byte originType;
    internal bool Cleared {get;private set;}
    internal DateTimeOffset? NextDeadline=>timers.Values.Select(timer=>(DateTimeOffset?)timer.Due).Min();

    internal SiroccoHardBattle100(SiroccoHardCombatPlan100 combat,int phase)
    {
        this.combat=combat;
        plan=combat.Phases[phase-1];
        coffins=combat.Coffins.Where(row=>plan.Source.SharedBossDungeons.Contains(row.Dungeon)).ToImmutableDictionary(row=>row.Dungeon);
        board=plan.Source.InitialStates.ToDictionary();
    }

    internal int Symbol(uint id)=>symbols.GetValueOrDefault(checked((int)id));
    internal RaidDungeonState State(int dungeon)=>board.GetValueOrDefault(dungeon,RaidDungeonState.Hide);
    internal bool Owns(int dungeon,Guid run)=>!Cleared&&run!=Guid.Empty&&runs.GetValueOrDefault(dungeon)==run;
    internal bool CanEnter(int dungeon)=>!Cleared&&State(dungeon)==RaidDungeonState.Open&&!runs.ContainsKey(dungeon);

    internal SiroccoHardChanges100 Initialize(DateTimeOffset now)=>Run(new(SiroccoHardEvent100.Initialize),now);

    internal SiroccoHardChanges100? Enter(int dungeon,Guid run,DateTimeOffset now)
    {
        if(run==Guid.Empty||clearedRuns.Contains(run)||runs.ContainsValue(run)||!CanEnter(dungeon))return null;
        runs.Add(dungeon,run);
        return Run(new(SiroccoHardEvent100.Enter,dungeon),now);
    }

    internal SiroccoHardChanges100? LoadMap(int dungeon,Guid run,int map,DateTimeOffset now)
    {
        if(!Owns(dungeon,run)||!plan.Maps[dungeon].Contains(map)||
           coffins.TryGetValue(dungeon,out var coffin)&&coffin.Map==map)return null;
        loadedMaps[dungeon]=map;
        return Run(new(SiroccoHardEvent100.LoadMap,map),now);
    }

    internal SiroccoHardChanges100? LoadCoffin(int dungeon,Guid run,int map,Guid world,ushort controller,uint template,DateTimeOffset now)
    {
        if(!Owns(dungeon,run)||!coffins.TryGetValue(dungeon,out var coffin)||coffin.Map!=map||
           template!=combat.Controller||world==Guid.Empty||controller is 0 or ushort.MaxValue||
           !coffinWorlds.TryAdd(dungeon,new(world,controller)))return null;
        loadedMaps[dungeon]=map;
        return Run(new(SiroccoHardEvent100.LoadMap,map),now);
    }

    internal SiroccoHardChanges100? RecordCoffinDamage(int dungeon,Guid run,Guid world,ushort controller,
        uint key,uint value,DateTimeOffset now)
    {
        if(!OwnsCoffin(dungeon,run,world,controller)||coffins[dungeon].Damage!=key||
           value>combat.MaximumHealth||value<=coffinWorlds[dungeon].Damage)return null;
        coffinWorlds[dungeon].Damage=value;
        return ApplySymbols([(key,value)],now);
    }

    private bool OwnsCoffin(int dungeon,Guid run,Guid world,ushort controller)=>
        Owns(dungeon,run)&&coffinWorlds.TryGetValue(dungeon,out var current)&&
        world==current.World&&controller==current.Controller&&loadedMaps.GetValueOrDefault(dungeon)==coffins[dungeon].Map&&
        !clearedRuns.Contains(run);

    internal bool IsLethalController(int dungeon,Guid run,Guid world,ushort controller)=>
        OwnsCoffin(dungeon,run,world,controller)&&coffinWorlds[dungeon].Damage>0&&Symbol(combat.Health)>0&&
        coffinWorlds.Values.Sum(row=>(long)row.Damage)>=Symbol(combat.Health);

    internal SiroccoHardChanges100? Retreat(int dungeon,Guid run,DateTimeOffset now)
    {
        if(!Owns(dungeon,run))return null;
        runs.Remove(dungeon);
        ForgetMap(dungeon);
        return clearedRuns.Contains(run)?new():Run(new(SiroccoHardEvent100.Retreat,dungeon),now);
    }

    // The four opening gates use their ordered guardian proof before the
    // combined advance timer. They are never ordinary dungeon clears.
    internal SiroccoHardChanges100? ConfirmDungeonClear(int dungeon,Guid run,DateTimeOffset now)
    {
        if(!Owns(dungeon,run)||plan.Doors.Contains(dungeon)||coffins.ContainsKey(dungeon))return null;
        return ConfirmClear(dungeon,run,now);
    }

    internal SiroccoHardChanges100? ConfirmCoffinClear(int dungeon,Guid run,Guid world,ushort controller,DateTimeOffset now)
    {
        if(!OwnsCoffin(dungeon,run,world,controller))return null;
        var proof=new SiroccoHardTerminal100(false,(uint)Symbol(combat.Health),[CoffinReceipt(dungeon,coffinWorlds[dungeon])],now);
        var participants=coffinWorlds.Values.Select(room=>room.World).ToArray();
        var change=ConfirmClear(dungeon,run,now);
        if(change is {PhaseCleared:true})
        {
            change.Terminal=proof;
            change.FinishedCoffinWorlds=participants;
        }
        return change;
    }

    private SiroccoHardChanges100? ConfirmClear(int dungeon,Guid run,DateTimeOffset now)
    {
        if(!clearedRuns.Add(run))return null;
        var changes=new SiroccoHardChanges100();
        var cues=new Queue<SiroccoHardCue100>();
        var previous=State(dungeon);
        cues.Enqueue(new(SiroccoHardEvent100.Clear,dungeon));
        Execute(cues,changes,now);
        if(!Cleared&&previous==RaidDungeonState.Open&&State(dungeon)==previous)
        {
            SetState(dungeon,RaidDungeonState.Clear,cues,changes);
            Execute(cues,changes,now);
        }
        return changes;
    }

    // The guardian-order service must accept all four original encounters
    // before advancing the board. Resources prove the slot-to-symbol mapping.
    internal SiroccoHardChanges100? ConfirmOpeningGuardians(IReadOnlyDictionary<int,Guid> verifiedRuns,DateTimeOffset now)
    {
        if(plan.Doors.IsEmpty||verifiedRuns.Count!=plan.Doors.Count||!combat.Gates.All(gate=>
            Owns(gate.Dungeon,verifiedRuns.GetValueOrDefault(gate.Dungeon))&&loadedMaps.GetValueOrDefault(gate.Dungeon)==gate.BossMap))
            return null;
        clearedRuns.UnionWith(verifiedRuns.Values);
        var reports=combat.Gates.Select(gate=>(gate.DefeatedSymbol,1u)).ToImmutableArray();
        return ApplySymbols(reports,now);
    }

    private SiroccoHardChanges100 ApplySymbols(ImmutableArray<(uint Symbol,uint Value)> reports,DateTimeOffset now)
    {
        var changes=new SiroccoHardChanges100();
        if(Cleared)return changes;
        var cues=new Queue<SiroccoHardCue100>();
        foreach(var (symbol,value) in reports)SetSymbol(checked((int)symbol),checked((int)value),cues,changes);
        Execute(cues,changes,now);
        return changes;
    }

    internal SiroccoHardChanges100 Tick(DateTimeOffset now)
    {
        var changes=new SiroccoHardChanges100();
        var cues=new Queue<SiroccoHardCue100>();
        while(!Cleared)
        {
            var next=timers.Where(row=>row.Value.Due<=now).OrderBy(row=>row.Value.Due)
                .ThenBy(row=>row.Key.Kind).ThenBy(row=>row.Key.Owner).FirstOrDefault();
            if(next.Value is not {} expired)break;
            SiroccoHardTerminal100? resonance=expired.Wire==combat.ResonanceTimer?
                new(true,(uint)Symbol(combat.Health),coffinWorlds.OrderBy(row=>row.Key)
                    .Select(row=>CoffinReceipt(row.Key,row.Value)).ToArray(),expired.Due):null;
            timers.Remove(next.Key);
            changes.Timers.Add((expired.Wire,null));
            if(expired.Reserved is {} state)SetState(next.Key.Owner,state,cues,changes);
            cues.Enqueue(new(SiroccoHardEvent100.Timer,next.Key.Kind,next.Key.Owner));
            Execute(cues,changes,expired.Due);
            if(changes.PhaseCleared&&resonance is not null)
            {
                changes.Terminal=resonance;
                changes.FinishedCoffinWorlds=resonance.Coffins.Select(room=>room.World).ToArray();
            }
        }
        return changes;
    }

    private SiroccoHardChanges100 Run(SiroccoHardCue100 cue,DateTimeOffset now)
    {
        var changes=new SiroccoHardChanges100();
        var cues=new Queue<SiroccoHardCue100>();
        cues.Enqueue(cue);
        Execute(cues,changes,now);
        return changes;
    }

    private void Execute(Queue<SiroccoHardCue100> cues,SiroccoHardChanges100 changes,DateTimeOffset now)
    {
        while(!Cleared&&cues.TryDequeue(out var cue))
        {
            if(!plan.Rules.TryGetValue(cue,out var rules))continue;
            foreach(var rule in rules)
            {
                if(!rule.Conditions.All(Matches))continue;
                foreach(var effect in rule.Effects)
                {
                    switch(effect.Action)
                    {
                        case SiroccoHardAction100.Set:
                            SetSymbol(effect.Key,effect.Value,cues,changes);
                            break;
                        case SiroccoHardAction100.Add:
                            SetSymbol(effect.Key,checked(symbols.GetValueOrDefault(effect.Key)+effect.Value),cues,changes);
                            break;
                        case SiroccoHardAction100.Subtract:
                            SetSymbol(effect.Key,Math.Max(0,symbols.GetValueOrDefault(effect.Key)-effect.Value),cues,changes);
                            break;
                        case SiroccoHardAction100.SubtractSymbol:
                            SetSymbol(effect.Key,Math.Max(0,symbols.GetValueOrDefault(effect.Key)-symbols.GetValueOrDefault(effect.Value)),cues,changes);
                            break;
                        case SiroccoHardAction100.SetState:
                            SetState(effect.Key,(RaidDungeonState)effect.Value,cues,changes);
                            break;
                        case SiroccoHardAction100.ReserveState:
                            SetTimer(2,effect.Key,effect.Duration,(RaidDungeonState)effect.Value,changes,now);
                            break;
                        case SiroccoHardAction100.SetTimer:
                            SetTimer(effect.Key,effect.Value,effect.Duration,null,changes,now);
                            break;
                        case SiroccoHardAction100.ResetTimer:
                            if(timers.Remove((effect.Key,effect.Value),out var timer))changes.Timers.Add((timer.Wire,null));
                            break;
                        case SiroccoHardAction100.Eject:
                        case SiroccoHardAction100.EjectWithoutPenalty:
                            Eject(effect.Key,effect.Action==SiroccoHardAction100.Eject,cues,changes);
                            break;
                        case SiroccoHardAction100.AssignForms:
                        case SiroccoHardAction100.RotateForms:
                            changes.Forms.Add(effect.Action);
                            ChangeForms(effect.Action,cues,changes);
                            break;
                        case SiroccoHardAction100.ClearPhase:
                            Cleared=true;changes.PhaseCleared=true;
                            foreach(var active in timers.Values)changes.Timers.Add((active.Wire,null));
                            timers.Clear();
                            return;
                    }
                }
            }
        }
    }

    private bool Matches(SiroccoHardTest100 test)=>test.Condition switch
    {
        SiroccoHardCondition100.Equal=>symbols.GetValueOrDefault(test.Key)==test.Value,
        SiroccoHardCondition100.AtLeast=>symbols.GetValueOrDefault(test.Key)>=test.Value,
        SiroccoHardCondition100.AtMost=>symbols.GetValueOrDefault(test.Key)<=test.Value,
        SiroccoHardCondition100.DungeonState=>(int)State(test.Key)==test.Value,
        SiroccoHardCondition100.OccupiedDoors=>runs.Keys.Count(plan.Doors.Contains)==test.Value,
        _=>false
    };

    private void SetSymbol(int key,int value,Queue<SiroccoHardCue100> cues,SiroccoHardChanges100 changes)
    {
        bool changed=!symbols.TryGetValue(key,out int before)||before!=value;
        if(!changed&&key!=plan.Floor&&key!=plan.KickOut)return;
        symbols[key]=value;
        changes.Symbols.Add((checked((uint)key),checked((uint)value)));
        cues.Enqueue(new(SiroccoHardEvent100.Symbol,key));
        if(key==plan.KickOut&&value==1)
            foreach(int dungeon in runs.Keys.ToArray())Eject(dungeon,true,cues,changes);
    }

    private void SetState(int dungeon,RaidDungeonState state,Queue<SiroccoHardCue100> cues,SiroccoHardChanges100 changes)
    {
        if(board[dungeon]==state)return;
        board[dungeon]=state;
        changes.Board.Add((dungeon,state));
        cues.Enqueue(new(SiroccoHardEvent100.DungeonState,dungeon));
    }

    private void Eject(int dungeon,bool penalized,Queue<SiroccoHardCue100> cues,SiroccoHardChanges100 changes)
    {
        if(!runs.Remove(dungeon,out var run))return;
        ForgetMap(dungeon);
        changes.Returns.Add((dungeon,penalized));
        if(!clearedRuns.Contains(run))cues.Enqueue(new(SiroccoHardEvent100.Retreat,dungeon));
    }

    private void ForgetMap(int dungeon)
    {
        loadedMaps.Remove(dungeon);
        coffinWorlds.Remove(dungeon);
    }

    private SiroccoHardCoffinReceipt100 CoffinReceipt(int dungeon,CoffinWorld room)=>
        new(dungeon,coffins[dungeon].Map,runs[dungeon],room.World,room.Controller,room.Damage);

    private void ChangeForms(SiroccoHardAction100 action,Queue<SiroccoHardCue100> cues,SiroccoHardChanges100 changes)
    {
        if(action==SiroccoHardAction100.AssignForms)
        {
            int offset=RandomNumberGenerator.GetInt32(formTypes.Length);
            for(int i=0;i<formTypes.Length;i++)formTypes[i]=combat.Forms[(offset+i)%formTypes.Length].Type;
            originType=formTypes[RandomNumberGenerator.GetInt32(1,formTypes.Length)];
            SetSymbol((int)combat.OriginType,originType,cues,changes);
        }
        else (formTypes[0],formTypes[1],formTypes[2])=(formTypes[2],formTypes[0],formTypes[1]);
        for(int i=0;i<combat.Coffins.Length;i++)SetSymbol((int)combat.Coffins[i].Type,formTypes[i],cues,changes);
        SetSymbol((int)combat.MatchingType,formTypes[0]==originType?1:0,cues,changes);
    }

    private void SetTimer(int kind,int owner,int seconds,RaidDungeonState? reserved,SiroccoHardChanges100 changes,DateTimeOffset now)
    {
        var key=(kind,owner);
        var due=now.AddSeconds(seconds);
        if(timers.TryGetValue(key,out var old)&&old.Due==due)
        {
            if(reserved.HasValue)timers[key]=old with{Reserved=reserved};
            return;
        }
        var wire=new LateRaidTimer100(checked((byte)kind),checked((uint)owner),seconds);
        timers[key]=new(wire,due,reserved);
        changes.Timers.Add((wire,due));
    }
}
