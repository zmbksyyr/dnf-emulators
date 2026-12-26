using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal (CharRow? Row, List<int> Spring2022Milestones) CommitCart(CharRow row,List<(int Slot,long ItemId,long Count)> inv,
        List<(int Slot,long ItemId,int Period,long PurchasedAt,long Count,int Ability)> avatars,int cost,List<GiftCatalog.Reward> premiums,int goldCost=0,bool kingPack=false,int mileage=0,bool weddingDiscount=false,uint[] packs=null,List<(int Slot,long Item,long Count)> bonuses=null)
    {
        var springMilestones=new List<int>();
        if(cost<0 || goldCost<0 || (cost==0 && goldCost==0) || GetGold(row)<goldCost)return (null,springMilestones);
        SeasonState season=null;
        if(packs is {Length:>0})
        {
            if(kingPack || premiums.Count!=0 || bonuses==null)return (null,springMilestones);
            season=GetSeason(row.AccountId);
            foreach(uint code in packs)
            {
                var count=Festival.Bump(season,"fest/buy/"+code);
                if(code==1999003 && count%10==0)springMilestones.Add(count);
                int bonus=code switch {
                    1999006 when count<=10 => 490709641+count,
                    1999006 => 490709629, 1999007 when count==1 => 490709188,
                    1999003 when count==1 => 490710489, _=>0};
                if(bonus!=0 && !BladeSongGrant(inv,bonus,bonus==490709629?100:1,bonuses,GetExpansionExtraSlots(row)))return (null,springMilestones);
    }
}
        var state=WithAvatarInventory(WithInventory(row.StateJson,inv),avatars);
        if(goldCost>0) state=WithGold(state,GetGold(row)-goldCost);
        var saved=premiums.Count==0 && !kingPack ? SaveMileagePurchase(row,state,cost,mileage,weddingDiscount,season) : CommitPremiumGift(row,state,premiums,cost,kingPack);
        return (saved,saved==null?new List<int>():springMilestones);
    }
}
