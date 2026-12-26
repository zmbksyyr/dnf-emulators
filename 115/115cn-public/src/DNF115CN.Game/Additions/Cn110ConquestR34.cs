#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public static class Cn110ConquestR34
{
    public enum Dungeon { ApostateCastle, CelestialLibrary, AzureShip, FinalTrial, MoonLake }
    public sealed record Rule(int WeeklyRewards, int ReconnectSeconds, int Revives, int Rooms, int Layouts, bool CardReward);
    public sealed record Run(Dungeon Dungeon, int Stage, int RevivesLeft, DateTimeOffset Deadline, int Seed, bool Retreated)
    {
        public Run Retreat() => this with { Retreated = true };
        public Run Resume(DateTimeOffset now) => now <= Deadline ? this with { Retreated=false } : throw new InvalidOperationException("resume expired");
        public Run ClearStage() => this with { Stage=Stage+1, Retreated=false };
        public Run Revive() => RevivesLeft > 0 ? this with { RevivesLeft=RevivesLeft-1 } : throw new InvalidOperationException("no revives");
    }

    public static Rule Get(Dungeon d) => d switch
    {
        Dungeon.ApostateCastle => new(2,300,5,16,3,true),
        Dungeon.CelestialLibrary => new(2,300,5,19,1,true),
        Dungeon.AzureShip => new(2,300,8,0,1,true),
        Dungeon.FinalTrial => new(2,300,5,4,6,true),
        Dungeon.MoonLake => new(2,300,8,0,3,true),
        _ => throw new ArgumentOutOfRangeException(nameof(d))
    };

    public static Run Start(Dungeon d, DateTimeOffset now, int seed)
    {
        var r=Get(d);
        return new(d,0,r.Revives,now.AddSeconds(r.ReconnectSeconds),seed,false);
    }

    public static int ApostateLayout(int seed) => Math.Abs(seed % 3);
    public static int[] TrialBossOrder(int seed)
    {
        var a=new[]{0,1,2};
        var rng=new Random(seed);
        for(int i=a.Length-1;i>0;i--){int j=rng.Next(i+1);(a[i],a[j])=(a[j],a[i]);}
        return a;
    }
    public static (int first,int second) LibraryMemoryBuffs(int seed)
    {
        var rng=new Random(seed);
        int a=rng.Next(6), b;
        do b=rng.Next(6); while(b==a);
        return (a,b);
    }
    public static int MoonLakeMaxRevives(int bonus) => Math.Clamp(8+bonus,8,12);
    public static bool RewardEligible(int weeklyClaims) => weeklyClaims < 2;
    public static bool CanContinue(Run run, DateTimeOffset now) => run.Retreated && now <= run.Deadline;
    public static bool BossTimerRequired(Dungeon d, bool eliteSkipped) => d==Dungeon.CelestialLibrary && eliteSkipped;
}
