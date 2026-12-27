#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
public static class Cn110CollectionR38
{
    public sealed record Cosmetic(long InstanceId,string Owner,DateTimeOffset? Expires,string Appearance);
    public static int ArtifactDressEnergy(int current,int gain)=>Math.Clamp(current+gain,0,100);
    public static Cosmetic StoreTitle(Cosmetic c,string account)=>c with{Owner=account};
    public static Cosmetic RestoreWeaponAppearance(Cosmetic c,string appearance)=>c with{Appearance=appearance};
    public static int RandomOrbResult(int seed,int choices)=>choices<=0?throw new ArgumentOutOfRangeException(nameof(choices)):Math.Abs(seed%choices);
    public sealed record Nirvana(int WeeklyUsed,bool Pending,string ItemKey);
    public static Nirvana GenerateNirvana(Nirvana s,string item)=>s.WeeklyUsed>=3?throw new InvalidOperationException("weekly"):new(s.WeeklyUsed+1,true,item);
    public static Nirvana ClaimNirvana(Nirvana s)=>s.Pending?s with{Pending=false}:s;
}
