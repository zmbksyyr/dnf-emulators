#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110OtherworldBoundaryR35
{
    public enum Difficulty { Normal, Adventure, Warrior }
    public sealed record Run(int Route, int Stage, int Deaths, int HarmonyLevel, int HarmonySpent, DateTimeOffset Deadline, bool Retreated, bool Finished);
    public static int RouteCount => 6;
    public static int WeeklyRewards => 2;
    public static bool CanEnter(Difficulty difficulty) => difficulty is Difficulty.Normal or Difficulty.Adventure or Difficulty.Warrior;
    public static Run Start(int route, DateTimeOffset now)
    {
        if(route is <0 or >=6) throw new ArgumentOutOfRangeException(nameof(route));
        return new(route,0,0,0,0,now.AddMinutes(30),false,false);
    }
    public static Run Revive(Run r) => r with { Deaths=r.Deaths+1 };
    public static Run ClearStage(Run r) => r with { Stage=r.Stage+1 };
    public static Run Retreat(Run r) => r with { Retreated=true };
    public static Run Resume(Run r, DateTimeOffset now) => r.Retreated && now<=r.Deadline ? r with { Retreated=false } : throw new InvalidOperationException("run unavailable");
    public static Run Abandon(Run r) => r with { Finished=true, Retreated=false };
    public static Run UpgradeHarmony(Run r, int cost)
    {
        if(r.HarmonyLevel>=4) throw new InvalidOperationException("max harmony");
        return r with { HarmonyLevel=r.HarmonyLevel+1, HarmonySpent=r.HarmonySpent+Math.Max(0,cost) };
    }
    public static Run ResetHarmony(Run r, out int refund)
    {
        refund=r.HarmonySpent;
        return r with { HarmonyLevel=0, HarmonySpent=0 };
    }
    public static bool CardReward(Run r) => r.Stage>=1 && !r.Finished;
    public static bool BonusHarmonyDrop(Run r, bool rewardEligible) => rewardEligible && r.HarmonyLevel>0;
}
