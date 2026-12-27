#nullable enable
using System;
namespace DNF115CN.Game.Protocol;
public static class Cn110CraftingR38
{
    public sealed record Item(int Enhance,int Amplify,int Enchant,int Fame,int Progress,bool Sealed,string Owner);
    public sealed record Wallet(int CharacterGold,int AccountGold,int Materials);
    public static (Item,Wallet) TransformBlackFang(Item i,Wallet w,int cost,bool useVault)
    { if(w.Materials<cost) throw new InvalidOperationException("materials"); return (i,w with{Materials=w.Materials-cost}); }
    public static bool DirigiPurifyAvailable(bool weaponEligible)=>weaponEligible;
    public static Item PersistRelic(Item i,bool unseal)=>i with{Sealed=!unseal};
    public static bool VaultAllowed(string owner,string vaultOwner)=>owner==vaultOwner;
    public static Item UpgradeMichel(Item i,int fameGain)=>i with{Fame=i.Fame+Math.Max(0,fameGain)};
    public static Item DebugDirigiWeapon(Item i,int delta,int cap)=>i with{Progress=Math.Min(cap,Math.Max(0,i.Progress+delta))};
    public static int CardUpgradeChance(bool guaranteed)=>guaranteed?100:0;
    public static int TrainingDiscountCost(int baseCost,int discountPercent)=>Math.Max(0,baseCost-(baseCost*discountPercent/100));
    public static bool AuraTeleportReady(DateTimeOffset now,DateTimeOffset next)=>now>=next;
}
