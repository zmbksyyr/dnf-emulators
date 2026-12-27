#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110EquipmentR36
{
    public sealed record VaultState(int NormalBracelets, int BlackFangBracelets, int Slots, int Used, bool OldFusionEquipped);
    public static VaultState RegisterBracelet(VaultState s, bool blackFang)
    {
        if(s.Used>=s.Slots) throw new InvalidOperationException("vault full");
        return blackFang ? s with { BlackFangBracelets=s.BlackFangBracelets+1, Used=s.Used+1 } : s with { NormalBracelets=s.NormalBracelets+1, Used=s.Used+1 };
    }
    public static bool CanGenerateBlackFang(VaultState s) => s.BlackFangBracelets>0 || s.NormalBracelets>0;
    public static bool ShowSetCandidate(string? name) => !string.IsNullOrWhiteSpace(name);
    public sealed record Fusion(bool Fused, int PerfumeLines, bool ReturnedPerfume);
    public static Fusion FuseLegacy(bool weapon) => new(true,weapon ? 2 : 0,false);
    public static Fusion ReplaceOrSeparate(Fusion f) => f with { Fused=false, ReturnedPerfume=f.PerfumeLines>0 };
    public static bool CanPortableEnchant(bool deviceOwned) => deviceOwned;
    public static bool CanQualityAdjust(string slot) => slot is not ("title" or "creature" or "skin");
    public static bool ProtectionTicketConsumesOnFailure(bool protectedFailure) => protectedFailure;
}
