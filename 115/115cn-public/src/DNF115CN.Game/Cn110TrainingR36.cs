#nullable enable
using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public static class Cn110TrainingR36
{
    public sealed record Profile(int BestScore, string Report, string? LastGoldenBag, IReadOnlyList<string> BuffPresets);
    public static Profile SaveResult(Profile p, int score, string report) => p with { BestScore=Math.Max(p.BestScore,score), Report=report ?? string.Empty };
    public static Profile SaveBuffPreset(Profile p, int slot, string value)
    {
        if(slot is <0 or >=4) throw new ArgumentOutOfRangeException(nameof(slot));
        var list=new string[4];
        for(var i=0;i<4;i++) list[i]=i<p.BuffPresets.Count ? p.BuffPresets[i] : string.Empty;
        list[slot]=value ?? string.Empty;
        return p with { BuffPresets=list };
    }
    public static Profile RememberGoldenBag(Profile p, string bag) => p with { LastGoldenBag=bag };
}
