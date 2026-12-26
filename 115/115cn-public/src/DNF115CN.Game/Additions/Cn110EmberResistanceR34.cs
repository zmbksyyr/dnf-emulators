#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110EmberResistanceR34
{
    public sealed record Run(int Route, int Room, int RerollsLeft, int[] Cards, DateTimeOffset Deadline, bool Retreated, bool Failed);
    public static int WeeklyEntries => 3;
    public static int RouteCount => 16;
    public static int MapCount => 12;
    public static int TimeLimitSeconds => 1800;
    public static Run Start(int route, DateTimeOffset now)
    {
        if(route is <0 or >=16) throw new ArgumentOutOfRangeException(nameof(route));
        return new(route,0,1,Array.Empty<int>(),now.AddSeconds(TimeLimitSeconds),false,false);
    }
    public static Run ChooseCard(Run run, int card) => run with { Cards=[..run.Cards,card], Room=run.Room+1 };
    public static Run AutoChoose(Run run, int firstCandidate, int elapsedSeconds) =>
        elapsedSeconds >= 35 ? ChooseCard(run,firstCandidate) : run;
    public static Run Reroll(Run run) => run.RerollsLeft>0 ? run with { RerollsLeft=run.RerollsLeft-1 } : throw new InvalidOperationException("reroll spent");
    public static Run Retreat(Run run) => run with { Retreated=true };
    public static Run Resume(Run run) => run.Retreated ? run with { Retreated=false } : run;
    public static Run Die(Run run) => run with { Failed=true };
    public static bool TimedOut(Run run, DateTimeOffset now) => now >= run.Deadline;
    public static bool BasicReward(Run run) => !run.Failed && run.Room >= 4;
}
