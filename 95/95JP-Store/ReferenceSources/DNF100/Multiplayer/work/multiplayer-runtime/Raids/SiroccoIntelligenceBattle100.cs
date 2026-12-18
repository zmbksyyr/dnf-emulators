namespace Dnf100.Multiplayer.Raids;

internal sealed class SiroccoIntelligenceBattle100(SiroccoIntelligencePlan100 plan)
{
    private sealed class Support(SiroccoSupportPlan100 source)
    {
        internal readonly SiroccoSupportPlan100 Source=source;
        internal RaidDungeonState State=RaidDungeonState.Open;
        internal uint Stacks;
        internal DateTimeOffset? NextStack;
        internal DateTimeOffset? Reopen;
    }

    internal SiroccoIntelligencePlan100 Plan {get;}=plan;
    private readonly Dictionary<int,Support> supports=plan.Supports.ToDictionary(row=>row.Dungeon,row=>new Support(row));
    private readonly Dictionary<int,Guid> runs=[];
    internal bool Advanced {get;private set;}
    internal bool MainActive=>runs.ContainsKey(Plan.MainDungeon);
    internal bool Controls(int dungeon)=>dungeon==Plan.MainDungeon||supports.ContainsKey(dungeon);

    internal bool CanSelect(int dungeon)=>!Advanced&&
        (dungeon==Plan.MainDungeon||supports.GetValueOrDefault(dungeon)?.State==RaidDungeonState.Open);

    internal DateTimeOffset? NextDeadline=>supports.Values.SelectMany(support=>new[]{support.NextStack,support.Reopen}).Min();

    internal LateRaidBoardChanges100? Enter(int dungeon,Guid run,DateTimeOffset now)
    {
        if(Advanced||!Controls(dungeon)||!CanSelect(dungeon)||run==Guid.Empty||!runs.TryAdd(dungeon,run))return null;
        var effects=new LateRaidBoardChanges100();
        if(dungeon==Plan.MainDungeon)
        {
            effects.Symbols.Add((Plan.MainEntered,1));
            foreach(var support in supports.Values)
            {
                ClearStacks(support,effects);
                StartStackClock(support,now,effects);
            }
        }
        return effects;
    }

    internal LateRaidBoardChanges100? Complete(int dungeon,Guid run,DateTimeOffset now)
    {
        if(Advanced||run==Guid.Empty||runs.GetValueOrDefault(dungeon)!=run)return null;
        var effects=new LateRaidBoardChanges100();
        if(dungeon==Plan.MainDungeon)
        {
            Advanced=true;
            Reset(effects);
            effects.Symbols.Add((Plan.Floor,2));
            effects.Board.AddRange(Plan.NextBoard.Where(row=>row.State!=RaidDungeonState.Open));
            return effects;
        }
        var support=supports[dungeon];
        if(support.State!=RaidDungeonState.Open)return null;
        StopStackClock(support,effects);
        ClearStacks(support,effects);
        SetState(support,support.Source.AfterClear,effects);
        if(support.Source.ReopenTimer is {} timer)
        {
            support.Reopen=now.AddSeconds(timer.Seconds);
            effects.Timers.Add((timer,support.Reopen));
        }
        return effects;
    }

    internal LateRaidBoardChanges100? Leave(int dungeon,Guid run)
    {
        if(Advanced||run==Guid.Empty||runs.GetValueOrDefault(dungeon)!=run)return null;
        runs.Remove(dungeon);
        if(dungeon!=Plan.MainDungeon)return null;
        var effects=new LateRaidBoardChanges100();
        Reset(effects);
        foreach(var support in supports.Values)SetState(support,RaidDungeonState.Open,effects);
        effects.Board.Add((Plan.MainDungeon,RaidDungeonState.Open));
        return effects;
    }

    internal LateRaidBoardChanges100 Tick(DateTimeOffset now)
    {
        var effects=new LateRaidBoardChanges100();
        foreach(var support in supports.Values)
        {
            if(support.Reopen is {} reopened&&now>=reopened)
            {
                support.Reopen=null;
                SetState(support,RaidDungeonState.Open,effects);
                if(MainActive)
                {
                    ClearStacks(support,effects);
                    StartStackClock(support,reopened,effects);
                }
            }
            if(support.NextStack is {} next&&now>=next)
            {
                var spacing=TimeSpan.FromSeconds(support.Source.StackTimer.Seconds);
                long count=(now-next).Ticks/spacing.Ticks+1;
                support.Stacks=checked(support.Stacks+(uint)count);
                support.NextStack=next.AddTicks(checked(count*spacing.Ticks));
                effects.Symbols.Add((support.Source.Debuff,support.Stacks));
                effects.Timers.Add((support.Source.StackTimer,support.NextStack));
            }
        }
        return effects;
    }

    private void Reset(LateRaidBoardChanges100 effects)
    {
        runs.Clear();
        effects.EjectDungeons.UnionWith(supports.Keys);
        effects.Symbols.Add((Plan.MainEntered,0));
        foreach(var support in supports.Values)
        {
            StopStackClock(support,effects);
            ClearStacks(support,effects);
            if(support.Reopen is not null&&support.Source.ReopenTimer is {} timer)effects.Timers.Add((timer,null));
            support.Reopen=null;
        }
    }

    private static void SetState(Support support,RaidDungeonState state,LateRaidBoardChanges100 effects)
    {
        support.State=state;
        effects.Board.Add((support.Source.Dungeon,state));
    }

    private static void ClearStacks(Support support,LateRaidBoardChanges100 effects)
    {
        support.Stacks=0;
        effects.Symbols.Add((support.Source.Debuff,0));
    }

    private static void StartStackClock(Support support,DateTimeOffset now,LateRaidBoardChanges100 effects)
    {
        support.NextStack=now.AddSeconds(support.Source.StackTimer.Seconds);
        effects.Timers.Add((support.Source.StackTimer,support.NextStack));
    }

    private static void StopStackClock(Support support,LateRaidBoardChanges100 effects)
    {
        support.NextStack=null;
        effects.Timers.Add((support.Source.StackTimer,null));
    }
}
