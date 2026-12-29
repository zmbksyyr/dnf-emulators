#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

public static class Cn110ConsumableShopR36
{
    public sealed record Wallet(long Gold, long AccountGold, int JoyTokens, int Tokens, int Cera);
    public static bool CanOpenBeastPartBox(string job) => !string.IsNullOrWhiteSpace(job);
    public static int UseMasteryCapsule(int current, int gain) => Math.Max(0,current)+Math.Max(0,gain);
    public static Wallet RedeemJoyTokenBox(Wallet w, int amount) => w with { JoyTokens=w.JoyTokens+Math.Max(0,amount) };
    public static (int Move,int Evade,int Crit) CardCollectionBonus(bool completed) => completed ? (3,3,3) : (0,0,0);
    public static bool CollectSpray(bool collectionReady) => collectionReady;
    public static Wallet BuyEmergencyCrystal(Wallet w, long price)
    {
        var fromGold=Math.Min(w.Gold,price);
        var rest=price-fromGold;
        if(w.AccountGold<rest) throw new InvalidOperationException("insufficient gold");
        return w with { Gold=w.Gold-fromGold, AccountGold=w.AccountGold-rest };
    }
    public static Wallet PayMall(Wallet w, int cost)
    {
        var joy=Math.Min(w.JoyTokens,cost); cost-=joy;
        var tok=Math.Min(w.Tokens,cost); cost-=tok;
        var cera=Math.Min(w.Cera,cost); cost-=cera;
        if(cost>0) throw new InvalidOperationException("insufficient balance");
        return w with { JoyTokens=w.JoyTokens-joy, Tokens=w.Tokens-tok, Cera=w.Cera-cera };
    }
    public static bool AuctionCanListJade(bool validItem) => validItem;
}
