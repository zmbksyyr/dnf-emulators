namespace Dnf100.Multiplayer.Raids;

internal sealed class SiroccoConsciousnessBattle100(SiroccoConsciousnessPlan100 plan)
{
    private sealed class Side(SiroccoConsciousnessSide100 source)
    {
        internal readonly SiroccoConsciousnessSide100 Source=source;
        internal bool Cleared;
        internal DateTimeOffset? ReopenAt;
    }

    private readonly Side[] sides=plan.Sides.Select(row=>new Side(row)).ToArray();
    private readonly Dictionary<int,Guid> runs=[];
    internal bool Active {get;private set;}
    internal bool Advanced=>sides.All(row=>row.Cleared);
    internal DateTimeOffset? NextDeadline=>sides.Select(row=>row.ReopenAt).Min();

    internal void Begin()=>Active=true;
    internal bool Controls(int dungeon)=>sides.Any(row=>row.Source.Main==dungeon||row.Source.Support==dungeon);
    internal bool CanSelect(int dungeon)=>Active&&sides.Any(row=>!row.Cleared&&
        (row.Source.Main==dungeon||row.Source.Support==dungeon&&row.ReopenAt is null));
    internal bool Enter(int dungeon,Guid run)=>run!=Guid.Empty&&CanSelect(dungeon)&&runs.TryAdd(dungeon,run);
    internal bool Owns(int dungeon,Guid run)=>run!=Guid.Empty&&runs.GetValueOrDefault(dungeon)==run;

    internal LateRaidBoardChanges100? Complete(int dungeon,Guid run,DateTimeOffset now)
    {
        if(!Owns(dungeon,run))return null;
        runs.Remove(dungeon);
        var side=sides.Single(row=>row.Source.Main==dungeon||row.Source.Support==dungeon);
        var effects=new LateRaidBoardChanges100();
        if(dungeon==side.Source.Support)
        {
            side.ReopenAt=now.AddSeconds(side.Source.Reopen.Seconds);
            effects.Symbols.Add((side.Source.Groggy,1));
            effects.Board.Add((dungeon,RaidDungeonState.Close));
            effects.Timers.Add((side.Source.Reopen,side.ReopenAt));
        }
        else
        {
            side.Cleared=true;
            side.ReopenAt=null;
            runs.Remove(side.Source.Support);
            effects.Symbols.Add((side.Source.Groggy,0));
            effects.Board.Add((dungeon,RaidDungeonState.Clear));
            effects.Board.Add((side.Source.Support,RaidDungeonState.Close));
            effects.Timers.Add((side.Source.Reopen,null));
            effects.EjectDungeons.Add(side.Source.Support);
            if(Advanced)
            {
                effects.Symbols.Add((plan.Floor,6));
                effects.Board.AddRange(plan.FinalBoard);
                foreach(var other in sides.Where(row=>row!=side))
                {
                    effects.Symbols.Add((other.Source.Groggy,0));
                    effects.Timers.Add((other.Source.Reopen,null));
                    effects.EjectDungeons.Add(other.Source.Support);
                }
            }
        }
        return effects;
    }

    internal LateRaidBoardChanges100? Leave(int dungeon,Guid run)
    {
        if(!Owns(dungeon,run))return null;
        runs.Remove(dungeon);
        var side=sides.SingleOrDefault(row=>row.Source.Main==dungeon);
        if(side is null)return null;
        var effects=new LateRaidBoardChanges100();
        effects.Symbols.Add((side.Source.Groggy,0));
        return effects;
    }

    internal LateRaidBoardChanges100 Tick(DateTimeOffset now)
    {
        var effects=new LateRaidBoardChanges100();
        foreach(var side in sides.Where(row=>row.ReopenAt is {} due&&due<=now))
        {
            side.ReopenAt=null;
            effects.Symbols.Add((side.Source.Groggy,0));
            effects.Board.Add((side.Source.Support,RaidDungeonState.Open));
        }
        return effects;
    }
}
