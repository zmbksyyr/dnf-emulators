using System.Collections.Immutable;

namespace Serve100.Game;

// Both attack rows have the same value. The matching client applies the
// physical/magical changes for this duration, never to the saved base stats.
public sealed record LocalRaidAttackBuff(int FlatAttack,int BonusPercent,uint DurationMilliseconds);

public static class LocalRaidPotions
{
    private static ImmutableHashSet<uint> Scope(params (int First,int Last)[] ranges)
        =>ranges.SelectMany(r=>Enumerable.Range(r.First,r.Last-r.First+1)).Select(id=>(uint)id).ToImmutableHashSet();

    // These are item permissions, independent of the dungeons a channel has opened.
    // In particular 100000373, 5000 and 291100383 are not in the respective lists.
    private static readonly ImmutableHashSet<uint> Sirocco=Scope((100000231,100000246),(100000261,100000275),
        (100000343,100000372),(100000374,100000374),(100000387,100000416),(100000447,100000476),(100000549,100000550));
    private static readonly ImmutableHashSet<uint> Ozma=Scope((100000592,100000612),(400001551,400001560));
    private static readonly ImmutableHashSet<uint> Prey=Scope((4988,4999),(5001,5003),(291100382,291100382),(291100384,291100397));
    private static readonly ImmutableHashSet<uint> FiendWar=Scope((5350,5358),(291100339,291100364));
    private static readonly ImmutableHashSet<uint> Practice=Scope((400000017,400000029));
    private static readonly ImmutableHashSet<uint> BlackPurgatory=ImmutableHashSet.Create(100000521u,100000526u,100000527u,100002663u);
    private static readonly ImmutableHashSet<uint> OculusAbyss=ImmutableHashSet.Create(100000213u);
    private static readonly ImmutableHashSet<uint> OculusGuide=ImmutableHashSet.Create(100000334u);

    public static ImmutableHashSet<uint>? Dungeons(uint item)=>item switch
    {
        10316274=>Sirocco,
        490021208 or 490021209=>Ozma,
        10308797 or 10308798 or 10308799 or 10312388 or 10312389 or 10312390=>Prey,
        490007845 or 490007846 or 490008623 or 10312384 or 10312385 or 10312387=>FiendWar,
        490011252 or 490011253 or 490011548=>Practice,
        10319601=>BlackPurgatory,
        10315106=>OculusAbyss,
        10316225=>OculusGuide,
        _=>null
    };

    public static LocalRaidAttackBuff? Attack(uint item)=>item switch
    {
        10308798 or 10312389 or 490007846 or 10312385 or 490011253=>new(175,12,60000),
        490021209=>new(0,30,30000),
        _=>null
    };
}
