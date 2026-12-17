using System;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class CharStore
{
    internal CharRow? CommitCart(CharRow row,List<(int Slot,long ItemId,long Count)> inv,
        List<(int Slot,long ItemId,int Period,long PurchasedAt,long Count,int Ability)> avatars,int cost,List<GiftCatalog.Reward> premiums)
    {
        if(cost<=0)return null;
        var state=WithAvatarInventory(WithInventory(row.StateJson,inv),avatars);
        return premiums.Count==0 ? CommitCharacterState(row,state,cost) : CommitPremiumGift(row,state,premiums,cost);
    }
}
