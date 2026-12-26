#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110EquipmentTransferR37
{
    public sealed record Wallet(int CharacterGold,int AccountGold,int Souls,int Crystals,int Fragments,int Stones);
    public sealed record TransferResult(Wallet Wallet,int AccountVaultSlot,bool Success);
    public static TransferResult Transfer(Wallet w,int firstEmptySlot,int souls,int crystals,int fragments,int gold,bool useAccountGold)
    {
        if(w.Souls<souls || w.Crystals<crystals || w.Fragments<fragments) throw new InvalidOperationException("materials");
        var charGold=Math.Min(w.CharacterGold,gold);
        var missing=gold-charGold;
        if(missing>0 && (!useAccountGold || w.AccountGold<missing)) throw new InvalidOperationException("gold");
        return new(w with { CharacterGold=w.CharacterGold-charGold, AccountGold=w.AccountGold-missing, Souls=w.Souls-souls,
            Crystals=w.Crystals-crystals, Fragments=w.Fragments-fragments },firstEmptySlot,true);
    }
    public static int RequiredTransferStones(int level,int rarity) => level>=115 || rarity>=5 ? 2 : 1;
    public static Wallet TransferWithStone(Wallet w,int count) => w.Stones>=count ? w with { Stones=w.Stones-count } : throw new InvalidOperationException("stones");
    public static int RegisterBlackFangAsNormal(int ordinaryCount,int blackFangCount,int cap) => Math.Min(cap,ordinaryCount+blackFangCount);
    public static bool ValidateOathStarSlots(bool hasOath,bool starMatches,int oathScore) => !hasOath || starMatches || oathScore>1200;
    public static bool CanCraftMistGodWeapon(int level) => level>=110;
    public static bool CanActivateConstellation(bool prerequisiteMet) => prerequisiteMet;
    public sealed record RelicInventory(int Sealed,int Unsealed);
    public static RelicInventory MigrateLegacyRelics(int registeredOld) => new(0,Math.Max(0,registeredOld));
    public static string ProtectionFailureMessage(bool ticketUsed) => ticketUsed ? "protected" : "failed";
    public static bool SyncImprintWeaponEffect(bool characterVisible,bool effectEnabled) => characterVisible && effectEnabled;
}
