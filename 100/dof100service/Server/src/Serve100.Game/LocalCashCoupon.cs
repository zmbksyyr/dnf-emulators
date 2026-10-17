using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalCashCouponRules
{
    // Native035210B0 creates one selectable row per coupon unit. C64 carries the
    // real inventory slot on each selected cart row; multiple rows may share it.
    public static ImmutableArray<LocalAssetDebit> Debits(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalCashBuySelection> lines,ImmutableArray<LocalCashOffer> offers,DateTimeOffset now)
    {
        if(lines.IsDefault||offers.IsDefault||lines.Length!=offers.Length||!before.Current(account))
            throw new InvalidDataException("Cash coupon cart or owner is invalid");
        var buyer=account.Selected??throw new InvalidDataException("Cash coupons require a selected character");
        var debits=new Dictionary<Guid,LocalAssetDebit>();long usedAt=now.ToUnixTimeSeconds();
        for(int i=0;i<lines.Length;i++)
        {
            var line=lines[i];var offer=offers[i];
            if(offer.RequiredCouponTemplates.IsDefault)
                throw new InvalidDataException("Cash coupon definition is incomplete");
            if(offer.RequiredCouponTemplates.IsEmpty)
            {
                if(offer.OriginalCommodity!=0||line.CouponTemplate!=0||line.CouponSlot!=0)
                    throw new InvalidDataException("Cash product has no matching coupon policy");
                continue;
            }
            if(!line.Ordinary||offer.Commodity!=line.Commodity||offer.Gold!=0||offer.NativeFreePointOnly||offer.OriginalCommodity is 0 or uint.MaxValue
                ||offer.OriginalCommodity==offer.Commodity||offer.RequiredCouponTemplates.Length>255
                ||offer.RequiredCouponTemplates.Any(t=>t is null||!LocalItemRules.ValidTemplate(t)||!t.PvfGiftItem
                    ||t.Kind!=LocalItemKind.Stackable||t.FirstBagSlot!=65||t.LastBagSlot!=120)
                ||offer.RequiredCouponTemplates.Select(t=>t.TemplateId).Distinct().Count()!=offer.RequiredCouponTemplates.Length
                ||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetAccountCargoCapacity!=0
                ||offer.TargetAvatarExpansion!=0||offer.NameTag is not null||offer.RevivalCoins||offer.PetTemplate is not null
                ||offer.BonusItems.IsDefault||!offer.BonusItems.IsEmpty||offer.AccountRestriction!=0||offer.AccountLimit!=0
                ||offer.CharacterRestriction!=0||offer.CharacterDailyLimit!=0)
                throw new InvalidDataException("Cash coupon purchase requires its verified ordinary product definition");
            var template=offer.RequiredCouponTemplates.SingleOrDefault(t=>t.TemplateId==line.CouponTemplate)
                ??throw new InvalidDataException("Cash coupon does not match this discounted product");
            var source=LocalItemRules.All(before).SingleOrDefault(row=>row.Location==0&&row.Slot==line.CouponSlot)
                ??throw new InvalidDataException("Cash coupon source slot is empty");
            if(!LocalItemRules.SameBoxSourceTemplate(source.Template,template)||source.InstanceId==Guid.Empty
                ||source.Count==0||source.Attributes.Locked||!LocalItemQuickSlots.OpenInventory(source,before)
                ||!LocalItemRules.OrdinaryNew(source)||!source.Detail.IsEmpty
                ||source.Attributes.ExpiresAt is {} expiry&&expiry<=usedAt
                ||template.ResourceExpiration is {} end&&end<=usedAt
                ||buyer.Level<template.MinimumLevel||buyer.Job>15||(template.UsableJobs&(1<<buyer.Job))==0)
                throw new InvalidDataException("Cash coupon source is expired locked or differs from its complete resource");
            uint count=checked((debits.TryGetValue(source.InstanceId,out var previous)?previous.Count:0)+1);
            if(count>source.Count)throw new InvalidDataException("Cash cart requires one coupon for each discounted row");
            debits[source.InstanceId]=new(source.InstanceId,count,source);
        }
        return debits.Values.ToImmutableArray();
    }
}
