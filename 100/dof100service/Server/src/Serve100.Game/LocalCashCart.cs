using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalCashCartPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,bool RefreshPets,ImmutableArray<uint> QualitySeeds);

// C64 checkout and its dedicated premium writer share one complete asset planner.
public static class LocalCashCartRules
{
    public static LocalCashCartPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        ImmutableArray<LocalCashBuySelection> cashLines,DateTimeOffset purchaseTime,ILocalCommerceCatalog catalog,
        ILocalItemTemplates templates,ILocalCashAvatarCatalog? avatars,ImmutableArray<uint>? frozenSeeds=null,ILocalSkillCatalog? skills=null)
    {
        LocalAssetsRules.Validate(before,account);
        if(cashLines.IsDefaultOrEmpty||cashLines.Length>255||cashLines.Any(row=>row is null||row.Commodity is 0 or uint.MaxValue||row.AvatarFlag>1)
            ||purchaseTime.ToUnixTimeSeconds()<=0||frozenSeeds is {} seeds&&(seeds.IsDefault||seeds.Length>65535))
            throw new InvalidDataException("Cash cart identity, time or quality proof is invalid");
        var character=account.Selected!;var nextCharacter=character;bool refreshPets=false;
        var chosen=ImmutableArray.CreateBuilder<uint>();int seedIndex=0;
        uint Seed()
        {
            uint value=frozenSeeds is {} values?(seedIndex<values.Length?values[seedIndex]:throw new InvalidDataException("Cash quality proof is incomplete"))
                :(uint)RandomNumberGenerator.GetInt32(1,999999999);
            if(value is 0 or >=999999999)throw new InvalidDataException("Cash quality seed is outside native bounds");
            seedIndex++;chosen.Add(value);return value;
        }
        LocalItemTemplate Template(uint id)=>templates.Get(id)??throw new InvalidDataException("Cash item template is unavailable");
        LocalAssetGrant Grant(uint id,uint count)
        {var t=Template(id);return new(t,count,new(t.Kind==LocalItemKind.Stackable?0u:Seed(),t.MaximumDurability));}
        var ordinaryLines=cashLines.Where(row=>row.Ordinary).ToImmutableArray();
        var cashOffers=ordinaryLines.Select(row=>catalog.ResolveCash(character,row.Commodity)).ToImmutableArray();
        // Native basket validation admits at most one character-slot service per checkout.
        if(cashOffers.Count(offer=>offer.CharacterSlot is not null)>1)
            throw new InvalidDataException("Only one character slot expansion is allowed per checkout");
        if(cashOffers.Where((offer,i)=>offer.Commodity!=ordinaryLines[i].Commodity||offer.Count==0
            ||!offer.NativeFreePointOnly&&(offer.Cera==0&&offer.Gold==0||offer.Cera!=0&&offer.Gold!=0)).Any())
            throw new InvalidDataException("Cash offer differs from the requested complete cart");
        foreach(var offer in cashOffers)
        {
            LocalCashPaymentRules.RequireOffer(offer);LocalCashOwnedItems.RequirePurchase(before,offer);
            if(offer.TargetAvatarExpansion!=0||offer.TargetAccountCargoCapacity!=0||offer.TargetPersonalCargoCapacity!=0||offer.TargetBagExpansion!=0)
                throw new InvalidDataException("Container expansion requires its separate single-product transaction");
        }
        if(cashLines.Any(row=>!row.Ordinary&&(row.CouponTemplate!=0||row.CouponSlot!=0)))
            throw new InvalidDataException("Cash avatar coupon has no verified product qualification");
        var couponDebits=LocalCashCouponRules.Debits(account,before,ordinaryLines,cashOffers,purchaseTime);
        for(int i=0;i<cashOffers.Length;i++)if(cashOffers[i].NameTag is {} tag)
        {
            var offer=cashOffers[i];
            if(cashLines.Length!=1||offer.TemplateId!=tag.Template.TemplateId||offer.Commodity!=tag.Commodity
                ||offer.Cera!=tag.Cera||offer.Count!=1||offer.BonusItems.Length!=0||offer.RevivalCoins||offer.PetTemplate is not null
                ||offer.AccountRestriction!=0||offer.CharacterRestriction!=0)
                throw new InvalidDataException("Name tag requires its verified single immediate purchase");
            LocalCashNameTagRules.RequireBuyer(character,tag);
        }
        long cashDebit=0,goldDebit=0,coinCredit=0;var cashGrants=ImmutableArray.CreateBuilder<LocalAssetGrant>();
        var petGrants=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>();
        var premiumState=before.Premium;
        var purchases=before.CashPurchases;
        var characterPurchases=character.Gameplay.CharacterCashPurchases;
        foreach(var cashOffer in cashOffers)
        {
            cashDebit=checked(cashDebit+cashOffer.Cera);
            goldDebit=checked(goldDebit+cashOffer.Gold);
            if(cashOffer.CharacterRestriction!=0)
            {
                if(cashOffer.AccountRestriction!=0 || cashOffer.AccountLimit!=0
                    || cashOffer.CharacterRestriction>int.MaxValue || cashOffer.CharacterDailyLimit is 0 or >byte.MaxValue
                    || characterPurchases is null || characterPurchases.Count>4096
                    || characterPurchases.Any(row=>row.Key is 0 or >int.MaxValue || row.Value is null
                        || row.Value.PeriodStart<=0 || row.Value.Count>byte.MaxValue))
                    throw new InvalidDataException("Cash character restriction or saved counter is invalid");
                if(cashOffer.CharacterPeriod is not (LocalCashPurchasePeriod.Daily or LocalCashPurchasePeriod.Lifetime))
                    throw new InvalidDataException("Character cash purchase period is unsupported");
                var previous=characterPurchases.GetValueOrDefault(cashOffer.CharacterRestriction);
                var characterWindow=LocalCashPurchaseLimits.Resolve(cashOffer.CharacterPeriod,purchaseTime,previous);
                if(characterWindow.Future)
                    throw new InvalidDataException("Character cash purchase period cannot move backwards");
                uint bought=checked(characterWindow.Used+1);
                if(bought>cashOffer.CharacterDailyLimit)
                    throw new InvalidDataException("Character daily cash purchase limit is reached");
                if(!characterPurchases.ContainsKey(cashOffer.CharacterRestriction) && characterPurchases.Count>=4096)
                    throw new InvalidDataException("Character cash restriction state capacity is full");
                characterPurchases=characterPurchases.SetItem(cashOffer.CharacterRestriction,new(characterWindow.Start,bought));
            }
            else if(cashOffer.CharacterDailyLimit!=0)
                throw new InvalidDataException("Character cash limit has no restriction identity");
            if(cashOffer.AccountRestriction!=0)
            {
                if(cashOffer.AccountRestriction>int.MaxValue || cashOffer.AccountLimit is 0 or >byte.MaxValue
                    ||(cashOffer.AccountPeriod==LocalCashPurchasePeriod.Lifetime
                        ?cashOffer.AccountLimit!=1||!catalog.AccountPurchaseCodes.Contains(cashOffer.AccountRestriction)
                        :cashOffer.AccountPeriod is not (LocalCashPurchasePeriod.Weekly or LocalCashPurchasePeriod.Monthly)))
                    throw new InvalidDataException("Cash account restriction definition is invalid");
                var previousPurchase=purchases.GetValueOrDefault(cashOffer.AccountRestriction);
                var window=LocalCashPurchaseLimits.Resolve(cashOffer.AccountPeriod,purchaseTime,previousPurchase);
                if(window.Future)throw new InvalidDataException("Cash purchase period cannot move backwards");
                uint bought=checked(window.Used+1);
                if(cashOffer.AccountLimit==0 || bought>cashOffer.AccountLimit)
                    throw new InvalidDataException("Account cash purchase limit is reached");
                purchases=purchases.SetItem(cashOffer.AccountRestriction,new(window.Start,bought));
            }
            if(LocalGuildHongbaoRules.IsItem(cashOffer.TemplateId))
                characterPurchases=LocalGuildHongbaoRules.CountPurchase(characterPurchases,cashOffer.Cera,purchaseTime);
            if(cashOffer.CharacterSlot is not null)
            {premiumState=LocalCharacterSlots.Buy(premiumState,cashOffer);continue;}
            if(cashOffer.BattlePass is not null)
            {premiumState=LocalBattlePassRules.Buy(premiumState,cashOffer);continue;}
            if(cashOffer==LocalPremiumRules.KingOffer)
            {premiumState=LocalPremiumRules.GrantKing(premiumState,purchaseTime);continue;}
            if(cashOffer.Premium is {} premium)
            {LocalPremiumRules.RequireOffer(cashOffer);premiumState=LocalPremiumRules.Extend(premiumState,premium,purchaseTime);continue;}
            if(cashOffer.SkillStyle is not null)
            {
                LocalSkillStyles.RequireOffer(cashOffer);
                nextCharacter=nextCharacter with {Gameplay=LocalSkillStyles.Grant(nextCharacter,
                    skills??throw new InvalidDataException("Skill style resources are unavailable"))};
                continue;
            }
            if(cashOffer.NameTag is not null)continue;
            if(cashOffer.RevivalCoins)
            {
                if(cashOffer.TemplateId!=1 || cashOffer.TargetBagExpansion!=0)
                    throw new InvalidDataException("Revival coin offer has an invalid delivery target");
                coinCredit=checked(coinCredit+cashOffer.Count);continue;
            }
            if(cashOffer.PetTemplate is {} pet)
            {
                if(cashOffer.Count!=1 || pet.TemplateId!=cashOffer.TemplateId || pet.Kind!=LocalSpecialItemKind.Pet
                    || !LocalSpecialAssetsRules.ValidTemplate(pet) || character.Level<pet.MinimumLevel || (pet.UsableJobs&(1<<character.Job))==0)
                    throw new InvalidDataException("Cash pet egg product does not permit selected character");
                var core=new byte[153];System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),pet.TemplateId);
                petGrants.Add(new(pet,new(0,0),core.ToImmutableArray(),Pet:new(Guid.Empty,0,"",1,0,100,0,0,0,0,0)));
                continue;
            }
            var cashTemplate=Template(cashOffer.TemplateId);
            if(cashOffer.NativeFreePointOnly&&(!cashTemplate.PvfGiftItem||cashTemplate.CashPackage))
                throw new InvalidDataException("Free point-only cash product requires a complete ordinary source");
            if(cashTemplate.Kind!=LocalItemKind.Stackable || character.Level<cashTemplate.MinimumLevel || (cashTemplate.UsableJobs&(1<<character.Job))==0)
                throw new InvalidDataException("Cash recovery product does not permit selected character");
            if(cashTemplate.CashPackage)
            {
                long expiry=cashTemplate.ResourceExpiration??throw new InvalidDataException("Cash package expiry is absent");
                if(expiry<=purchaseTime.ToUnixTimeSeconds())throw new InvalidDataException("Cash package has expired");
                var raw=new byte[119];System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiry));
                cashGrants.Add(new(cashTemplate,cashOffer.Count,new(0,0,ExpiresAt:expiry),raw.ToImmutableArray()));
                if(cashOffer.AutumnGifts is {} gifts)
                {
                    var previous=purchases.GetValueOrDefault(LocalAutumnPurchaseGifts.Counter);
                    uint ordinal=checked((previous?.Count??0)+1);
                    if(ordinal<=gifts.Boxes.Length)
                        cashGrants.Add(LocalGiftBoxRules.Grant(gifts.Boxes[(int)ordinal-1],1,purchaseTime));
                    else if(ordinal<=gifts.LastPurchase)
                        cashGrants.Add(LocalGiftBoxRules.Grant(gifts.Token,gifts.TokenCount,purchaseTime));
                    purchases=purchases.SetItem(LocalAutumnPurchaseGifts.Counter,new(0,ordinal));
                }
            }
            else if(cashTemplate.PvfGiftItem)cashGrants.Add(LocalGiftBoxRules.Grant(cashTemplate,cashOffer.Count,purchaseTime));
            else cashGrants.Add(Grant(cashOffer.TemplateId,cashOffer.Count));
            if(cashOffer.BonusItems.IsDefault || cashOffer.BonusItems.Length>255 || cashOffer.BonusItems.Any(bonus=>bonus.Count==0))
                throw new InvalidDataException("Cash product bonus list is unavailable");
            foreach(var bonus in cashOffer.BonusItems)cashGrants.Add(Grant(bonus.TemplateId,bonus.Count));
        }
        var avatarOffers=cashLines.Where(row=>!row.Ordinary).Select(row=>
        {
            var offer=(avatars??throw new InvalidDataException("Cash avatar delivery is unavailable"))
                .Resolve(character,row.Commodity,row.AvatarFlag,row.AbilityId,row.PurchaseModel);
            if(offer.Commodity!=row.Commodity||offer.AvatarFlag!=row.AvatarFlag||offer.AbilityId!=row.AbilityId||offer.PurchaseModel!=row.PurchaseModel)
                throw new InvalidDataException("Cash avatar quote differs from requested identity");
            return offer;
        }).ToImmutableArray();
        foreach(var avatarOffer in avatarOffers){LocalCashAvatarRules.RequireOffer(avatarOffer);cashDebit=checked(cashDebit+avatarOffer.Cera);}
        if(before.Cera<cashDebit)throw Funds(11);
        if(before.Gold<goldDebit)throw Funds(20);
        if(!avatarOffers.IsEmpty)nextCharacter=nextCharacter with {Gameplay=LocalSpecialAssetsRules.PlanGrant(nextCharacter.Gameplay,avatarOffers.Select(offer=>LocalCashAvatarRules.Grant(offer,purchaseTime,Seed())).ToImmutableArray())};
        var nameTags=cashOffers.Where(offer=>offer.NameTag is not null).Select(offer=>offer.NameTag!).ToImmutableArray();
        if(!nameTags.IsEmpty)nextCharacter=nextCharacter with {Gameplay=LocalCashNameTagRules.Append(nextCharacter.Gameplay,nameTags,purchaseTime)};
        if(petGrants.Count!=0)
        {
            nextCharacter=nextCharacter with {Gameplay=LocalSpecialAssetsRules.PlanGrant(nextCharacter.Gameplay,petGrants.ToImmutable())};
            refreshPets=true;
        }
        nextCharacter=nextCharacter with {Gameplay=nextCharacter.Gameplay with {CharacterCashPurchases=characterPurchases}};
        var next=LocalAssetMutations.PlanChange(account,before,couponDebits,cashGrants.ToImmutable(),new(Gold:-goldDebit,Coin:coinCredit,Cera:-cashDebit),nextCharacter:nextCharacter)
            with {CashPurchases=purchases,Premium=premiumState};
        if(frozenSeeds is {} supplied&&seedIndex!=supplied.Length)throw new InvalidDataException("Cash quality proof contains unused values");
        return new(nextCharacter,next,refreshPets,chosen.ToImmutable());
    }
    private static InvalidDataException Funds(ushort error)
    {var ex=new InvalidDataException("Insufficient funds for complete cart");ex.Data["CashError"]=error;return ex;}
}
