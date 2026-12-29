#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110OathR36
{
    public sealed record OathItem(int Rarity, int TuneLevel, bool FirstEquipMoviePlayed, bool ReturnedByMail);
    public static OathItem Convert(OathItem oldItem, int newRarity, bool vaultFull)
    {
        var tune=newRarity==oldItem.Rarity ? oldItem.TuneLevel : 0;
        return oldItem with { Rarity=newRarity, TuneLevel=tune, ReturnedByMail=vaultFull };
    }
    public static OathItem Equip(OathItem item) => item with { FirstEquipMoviePlayed=true };
    public static int RefundTune(int oldRarity, int newRarity, int spentSoul) => oldRarity==newRarity ? 0 : Math.Max(0,spentSoul);
    public static bool CanUseSoulMix(int sturdyA, int sturdyB, int need) => sturdyA+sturdyB>=need;
    public static bool LegacyFusionStoneSlotAllowed(bool oathPage) => oathPage;
    public static bool CharacterListVisibleAfterPrimordial(bool created) => true;
}
