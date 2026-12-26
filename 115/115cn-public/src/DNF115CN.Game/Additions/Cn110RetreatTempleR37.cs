#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110RetreatTempleR37
{
    public sealed record PartyState(bool Leader, bool InDungeon, bool ReturnedToTown, bool FailureReply);
    public static PartyState Retreat(PartyState s) => s.Leader
        ? s with { InDungeon=false, ReturnedToTown=true, FailureReply=false }
        : s with { FailureReply=true };
    public static bool BeshimaGateOpen(bool clientConditionMet, bool senirDefeated) => clientConditionMet;
    public sealed record EliteSquad(int Generation, int[] Seats);
    public static EliteSquad TransitionPhase(EliteSquad existing) => existing;
    public static int[] NormalizeSupportSeats(int[] seats)
    {
        var seen=new System.Collections.Generic.HashSet<int>();
        var result=new System.Collections.Generic.List<int>();
        foreach(var x in seats) if(seen.Add(x)) result.Add(x);
        return result.ToArray();
    }
}
