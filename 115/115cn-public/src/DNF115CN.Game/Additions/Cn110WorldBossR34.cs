#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110WorldBossR34
{
    public sealed record Run(DateTimeOffset Deadline, int Revives, bool Practice, bool Retreated, bool Finished);
    public static Run Start(DateTimeOffset now, bool practice) => new(now.AddSeconds(300),0,practice,false,false);
    public static Run Revive(Run run) => run with { Revives=run.Revives+1, Deadline=run.Practice ? run.Deadline : run.Deadline.AddSeconds(-20) };
    public static Run Retreat(Run run) => run with { Retreated=true };
    public static Run Resume(Run run) => run with { Retreated=false };
    public static Run Finish(Run run) => run with { Finished=true };
    public static bool TimedOut(Run run, DateTimeOffset now) => now >= run.Deadline;
    public static bool ConsumeFatigue => false;
    public static bool ConsumePracticeResources(bool practice) => !practice;
    public static bool CanReviveAfterPartyWipe(int secondsSinceWipe) => secondsSinceWipe <= 10;
}
