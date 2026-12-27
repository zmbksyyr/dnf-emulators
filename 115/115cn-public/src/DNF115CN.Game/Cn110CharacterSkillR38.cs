#nullable enable
using System;
using System.Collections.Generic;
namespace DNF115CN.Game.Protocol;
public static class Cn110CharacterSkillR38
{
    public sealed record RelicState(HashSet<int> UnsealedSlots,bool Persisted);
    public static RelicState RestoreRelic(IEnumerable<int> slots)=>new(new HashSet<int>(slots),true);
    public static bool RegisterRelicSlot(RelicState s,int slot)=>s.UnsealedSlots.Add(slot);
    public sealed record Oath(int Level,int Group,int Option,int StarFragments);
    public static Oath Strengthen(Oath o,int group,int option)=>o with{Level=o.Level+1,Group=group,Option=option};
    public static Oath SalvageStar(Oath o,int fragments)=>o with{StarFragments=o.StarFragments+Math.Max(0,fragments)};
    public static int BuySkillPage(int current,int cap)=>current<cap?current+1:current;
    public static int BuyAuctionContractDays(int current,int add,int accountCap)=>Math.Min(accountCap,current+Math.Max(0,add));
    public static bool ExplicitlyNotComplete(string feature)=>feature is "full-michel-raid" or "full-dirigi-raid";
}
