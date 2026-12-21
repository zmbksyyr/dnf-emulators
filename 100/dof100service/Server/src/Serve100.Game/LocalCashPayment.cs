namespace Serve100.Game;

public static class LocalCashPaymentRules
{
    public static void RequireOffer(LocalCashOffer offer)
    {
        // The only verified gold-paid product that also writes a weekly purchase counter.
        if(offer.Commodity==LocalPremiumRules.KingOffer.Commodity)
        {
            if(offer!=LocalPremiumRules.KingOffer)throw new InvalidDataException("King contract package price or weekly policy differs from PVF");
            return;
        }
        // Native point-only checkout accumulates the actual resource price,
        // including zero. Only a separately verified free weekly source can
        // enter this path; unknown zero-price rows remain unavailable.
        if(offer.NativeFreePointOnly&&(offer.Cera!=0||offer.Gold!=0
            ||offer.AccountRestriction is 0 or >int.MaxValue||offer.AccountLimit is 0 or >byte.MaxValue
            ||offer.AccountPeriod!=LocalCashPurchasePeriod.Weekly||offer.CharacterRestriction!=0||offer.CharacterDailyLimit!=0
            ||offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetAccountCargoCapacity!=0
            ||offer.TargetAvatarExpansion!=0||offer.NameTag is not null||offer.RevivalCoins||offer.PetTemplate is not null
            ||offer.BonusItems.IsDefault||!offer.BonusItems.IsEmpty||offer.OriginalCommodity!=0
            ||offer.RequiredCouponTemplates.IsDefault||!offer.RequiredCouponTemplates.IsEmpty
            ||offer.OwnedItemExclusions.IsDefault||!offer.OwnedItemExclusions.IsEmpty))
            throw new InvalidDataException("Free point-only cash product requires its verified weekly acquisition policy");
        if(offer.Gold!=0&&(offer.TargetBagExpansion!=0||offer.TargetPersonalCargoCapacity!=0
            ||offer.TargetAccountCargoCapacity!=0||offer.TargetAvatarExpansion!=0||offer.NameTag is not null
            ||offer.RevivalCoins||offer.PetTemplate is not null||offer.AccountRestriction!=0||offer.CharacterRestriction!=0
            ||offer.AccountLimit!=0||offer.CharacterDailyLimit!=0||offer.OwnedItemExclusions.IsDefault||!offer.OwnedItemExclusions.IsEmpty
            ||offer.BonusItems.IsDefault||!offer.BonusItems.IsEmpty||offer.OriginalCommodity!=0
            ||offer.RequiredCouponTemplates.IsDefault||!offer.RequiredCouponTemplates.IsEmpty))
            throw new InvalidDataException("Gold cash product requires its verified ordinary acquisition policy");
    }
}
