using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal (CharRow? Row, List<int> Spring2022Milestones) CommitCart(CharRow row,List<(int Slot,long ItemId,long Count)> inv,
        List<(int Slot,long ItemId,int Period,long PurchasedAt,long Count,int Ability)> avatars,int cost,List<GiftCatalog.Reward> premiums,int goldCost=0,bool kingPack=false,int mileage=0,bool weddingDiscount=false,uint[] packs=null,List<(int Slot,long Item,long Count)> bonuses=null,bool privilege=false,long food=0,long relics=0,bool voucherOnly=false)
    {
        var springMilestones=new List<int>();
        if(cost<0 || goldCost<0 || (cost==0 && goldCost==0 && !voucherOnly) || GetGold(row)<goldCost)return (null,springMilestones);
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
        ExpeditionSnapshot? team=null;
        if(privilege && (kingPack || premiums.Count!=0 || (team=NewPrivilege(row))==null))return (null,springMilestones);
        if(relics<0 || food<0 || relics>0 && (bonuses==null ||
            !BladeSongGrant(inv,490708135,relics,bonuses,GetExpansionExtraSlots(row))))return (null,springMilestones);
        var state=WithAvatarInventory(WithInventory(row.StateJson,inv),avatars);
        if(food>0)
        {
            var pets=PetInventory.Read(row);
            if(!AddPetFood(pets,food))return (null,springMilestones);
            state=PetInventory.Write(state,pets);
        }
        long redCost=EnvelopeCost(inv)-EnvelopeCost(GetInventory(row));
        if(redCost>0)
        {
            int prior=EnvelopeSpent(row,DateTimeOffset.UtcNow);
            if(redCost>50000-prior || cost<redCost)return (null,springMilestones);
            var root=System.Text.Json.Nodes.JsonNode.Parse(state)!.AsObject();
            root["guild_envelope_day"]=EnvelopeDay(DateTimeOffset.UtcNow);
            root["guild_envelope_spent"]=prior+(int)redCost;
            state=root.ToJsonString();
        }
        if(goldCost>0) state=WithGold(state,GetGold(row)-goldCost);
        var saved=premiums.Count==0 && !kingPack ? SaveMileagePurchase(row,state,cost,mileage,weddingDiscount,season,team) : CommitPremiumGift(row,state,premiums,cost,kingPack);
        return (saved,saved==null?new List<int>():springMilestones);
    }
}
