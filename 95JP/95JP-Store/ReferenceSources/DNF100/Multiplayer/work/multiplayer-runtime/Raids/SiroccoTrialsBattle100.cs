namespace Dnf100.Multiplayer.Raids;

internal sealed record SiroccoPhaseOneClear100(DateTimeOffset At,int FirstDungeon,Guid FirstWorld,int SecondDungeon,Guid SecondWorld);

internal sealed class SiroccoTrialsBattle100(SiroccoTrialsPlan100 plan)
{
    private sealed class Mirror(SiroccoMirrorPlan100 source)
    {
        internal readonly SiroccoMirrorPlan100 Source=source;
        internal DateTimeOffset? Failure;
        internal DateTimeOffset? Reopen;
    }

    private readonly Dictionary<int,Mirror> mirrors=plan.Mirrors.ToDictionary(row=>row.Dungeon,row=>new Mirror(row));
    private readonly Dictionary<int,RaidDungeonState> states=[];
    private readonly Dictionary<int,Guid> runs=[];
    private readonly Dictionary<int,Guid> defeatedShapes=[];
    private readonly Dictionary<int,uint> buffs=[];
    internal int Floor {get;private set;}
    internal SiroccoPhaseOneClear100? PhaseClear {get;private set;}
    internal bool PhaseCleared=>PhaseClear is not null;
    internal DateTimeOffset? NextDeadline=>mirrors.Values.SelectMany(row=>new[]{row.Failure,row.Reopen}).Min();

    internal bool CanSelect(int dungeon)=>!PhaseCleared&&states.TryGetValue(dungeon,out var state)&&state==RaidDungeonState.Open;

    internal void Begin(DateTimeOffset now,LateRaidBoardChanges100 effects)
    {
        if(Floor!=0)throw new InvalidOperationException("The Sirocco trials have already started");
        Floor=2;
        foreach(int dungeon in plan.FirstBosses)Set(dungeon,RaidDungeonState.Open,effects);
        foreach(var mirror in mirrors.Values)Open(mirror,now,effects);
    }

    internal bool Enter(int dungeon,Guid run)=>run!=Guid.Empty&&CanSelect(dungeon)&&runs.TryAdd(dungeon,run);
    internal bool Owns(int dungeon,Guid run)=>run!=Guid.Empty&&runs.GetValueOrDefault(dungeon)==run;

    internal LateRaidBoardChanges100? Loaded(int dungeon,Guid run,int map)
    {
        var shape=plan.Shapes.SingleOrDefault(row=>row.Main==dungeon&&row.BossMap==map);
        if(Floor!=3||shape is null||!Owns(dungeon,run)||states[shape.Support]!=RaidDungeonState.Close)return null;
        var effects=new LateRaidBoardChanges100();
        Set(shape.Support,RaidDungeonState.Open,effects);
        return effects;
    }

    internal LateRaidBoardChanges100? Complete(int dungeon,Guid run,DateTimeOffset now,Guid bossWorld=default)
    {
        if(!Owns(dungeon,run)||!CanSelect(dungeon))return null;
        if(plan.Shapes.Any(shape=>shape.Main==dungeon)&&(bossWorld==Guid.Empty||defeatedShapes.ContainsValue(bossWorld)))return null;
        runs.Remove(dungeon);
        var effects=new LateRaidBoardChanges100();
        if(mirrors.TryGetValue(dungeon,out var mirror))
        {
            Set(dungeon,RaidDungeonState.Close,effects);
            Stop(mirror,effects);
            mirror.Reopen=now.AddSeconds(mirror.Source.Reopen.Seconds);
            effects.Timers.Add((mirror.Source.Reopen,mirror.Reopen));
        }
        else if(plan.FirstBosses.Contains(dungeon))
        {
            Set(dungeon,RaidDungeonState.Clear,effects);
            if(plan.FirstBosses.All(IsClear))
            {
                Floor=3;
                effects.Symbols.Add((plan.Floor,3));
                foreach(var (target,state) in plan.SecondBoard)Set(target,state,effects);
            }
        }
        else
        {
            var shape=plan.Shapes.Single(row=>row.Main==dungeon||row.Support==dungeon);
            if(dungeon==shape.Support)
            {
                uint stack=checked(buffs.GetValueOrDefault(shape.Main)+1);
                buffs[shape.Main]=stack;
                effects.Symbols.Add((shape.Buff,stack));
            }
            else
            {
                defeatedShapes.Add(dungeon,bossWorld);
                Set(dungeon,RaidDungeonState.Clear,effects);
                ResetShape(shape,RaidDungeonState.Clear,effects);
                if(plan.Shapes.All(row=>IsClear(row.Main)))
                {
                    var mains=plan.Shapes.Select(row=>row.Main).Order().ToArray();
                    PhaseClear=new(now,mains[0],defeatedShapes[mains[0]],mains[1],defeatedShapes[mains[1]]);
                    effects.PhaseCleared=true;
                    runs.Clear();
                    effects.Symbols.Add((plan.Success,1));
                    effects.EjectDungeons.UnionWith(mirrors.Keys);
                    effects.EjectDungeons.UnionWith(plan.Shapes.Select(row=>row.Support));
                    foreach(var timer in mirrors.Values)Stop(timer,effects);
                }
            }
        }
        return effects;
    }

    internal LateRaidBoardChanges100? Leave(int dungeon,Guid run)
    {
        if(!Owns(dungeon,run))return null;
        runs.Remove(dungeon);
        var shape=plan.Shapes.SingleOrDefault(row=>row.Main==dungeon);
        if(shape is null)return null;
        var effects=new LateRaidBoardChanges100();
        ResetShape(shape,RaidDungeonState.Close,effects);
        return effects;
    }

    internal LateRaidBoardChanges100 Tick(DateTimeOffset now)
    {
        var effects=new LateRaidBoardChanges100();
        if(PhaseCleared)return effects;
        if(mirrors.Values.Any(row=>row.Failure is {} failure&&failure<=now))
        {
            runs.Clear();
            defeatedShapes.Clear();
            foreach(int dungeon in plan.Dungeons.Where(dungeon=>states.TryGetValue(dungeon,out var state)&&state!=RaidDungeonState.Hide))
                effects.EjectDungeons.Add(dungeon);
            if(Floor==2)
            {
                foreach(int dungeon in plan.FirstBosses)Set(dungeon,RaidDungeonState.Open,effects);
            }
            else
            {
                effects.Symbols.Add((plan.FloorFail,3));
                foreach(var shape in plan.Shapes)
                {
                    Set(shape.Main,RaidDungeonState.Open,effects);
                    ResetShape(shape,RaidDungeonState.Close,effects);
                }
            }
            effects.Symbols.Add((plan.Floor,checked((uint)Floor)));
            foreach(var mirror in mirrors.Values)
            {
                Stop(mirror,effects);
                Open(mirror,now,effects);
            }
        }
        else
        {
            foreach(var mirror in mirrors.Values.Where(row=>row.Reopen is {} reopen&&reopen<=now))
            {
                Stop(mirror,effects);
                Open(mirror,now,effects);
            }
        }
        return effects;
    }

    private bool IsClear(int dungeon)=>states[dungeon]==RaidDungeonState.Clear;

    private void ResetShape(SiroccoShapePlan100 shape,RaidDungeonState state,LateRaidBoardChanges100 effects)
    {
        buffs.Remove(shape.Main);
        runs.Remove(shape.Support);
        effects.Symbols.Add((shape.Buff,0));
        effects.EjectDungeons.Add(shape.Support);
        Set(shape.Support,state,effects);
    }

    private void Set(int dungeon,RaidDungeonState state,LateRaidBoardChanges100 effects)
    {
        states[dungeon]=state;
        effects.Board.Add((dungeon,state));
    }

    private void Open(Mirror mirror,DateTimeOffset now,LateRaidBoardChanges100 effects)
    {
        Set(mirror.Source.Dungeon,RaidDungeonState.Open,effects);
        mirror.Failure=now.AddSeconds(mirror.Source.Failure.Seconds);
        effects.Timers.Add((mirror.Source.Failure,mirror.Failure));
    }

    private static void Stop(Mirror mirror,LateRaidBoardChanges100 effects)
    {
        if(mirror.Failure is not null)effects.Timers.Add((mirror.Source.Failure,null));
        if(mirror.Reopen is not null)effects.Timers.Add((mirror.Source.Reopen,null));
        mirror.Failure=null;
        mirror.Reopen=null;
    }
}
