#nullable enable
using System;
namespace DNF115CN.Game.Protocol;
public static class Cn110RaidRuntimeR38
{
    public sealed record Nightmare(int Lives,int RetreatSeconds,bool Spawned,bool Phase2);
    public static Nightmare StartNightmare()=>new(2,0,true,false);
    public static Nightmare DefeatFirstLife(Nightmare n)=>n.Lives>1?n with{Lives=n.Lives-1,Phase2=true}:n;
    public static Nightmare Retreat(Nightmare n,int seconds)=>n with{RetreatSeconds=Math.Max(0,seconds)};
    public sealed record Raid(bool Active,bool Failed,int Phase,bool CanRebuild);
    public static Raid AbandonMistGod(Raid r)=>r with{Active=false,Failed=true,CanRebuild=true};
    public static bool GlobalDropApplies(bool registeredSpecialMode)=>registeredSpecialMode;
    public static bool OldConfigHasThreePhaseSource=>true;
}
