#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110CraftingR36
{
    public sealed record PerfumeResult(int Line1, int Line2, int BerylSpent, int SoulSpent);
    public static PerfumeResult GrantSiroccoPerfume(int seed, int beryl, int soul)
    {
        if(beryl<50 || soul<1) throw new InvalidOperationException("materials");
        var a=Math.Abs(seed)%100+1;
        var b=Math.Abs(seed/7)%100+1;
        return new(a,b,50,1);
    }
    public static bool LegacyFusionReplaceAllowed(bool owned) => owned;
    public static bool ReturnConversionBookOnExtract(bool primordialBlackFang) => primordialBlackFang;
}
