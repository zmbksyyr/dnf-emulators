using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCashAvatarOffer(uint Commodity,LocalSpecialTemplate Template,byte AvatarFlag,
    byte AbilityId,byte PurchaseModel,uint Cera);

public interface ILocalCashAvatarCatalog
{
    LocalAvatarBoxDefinition? FindBox(uint template)=>null;
    LocalCashAvatarOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel);
}

/// <summary>Verified seven-day, thirty-day and permanent socket-free avatars.</summary>
public static class LocalCashAvatarRules
{
    public const byte PermanentModel=3;

    public static uint LifetimeSeconds(byte model)=>model switch
    {1=>7*86400u,2=>30*86400u,PermanentModel=>0,_=>throw new InvalidDataException("Cash avatar creation model is unsupported")};

    public static void RequireOffer(LocalCashAvatarOffer offer)
    {
        if(offer.Commodity is 0 or uint.MaxValue || offer.AvatarFlag!=0 || offer.AbilityId==byte.MaxValue
            || offer.PurchaseModel is not (1 or 2 or PermanentModel) || offer.Cera is 0 or >int.MaxValue
            || offer.Template.Kind!=LocalSpecialItemKind.Avatar || !LocalSpecialAssetsRules.ValidTemplate(offer.Template)
            || offer.Template.RelativeLifetimeSeconds!=LifetimeSeconds(offer.PurchaseModel)
            || offer.Template.ResourceExpiration is not null || offer.Template.DailyDeletion || offer.Template.WeeklyDeletionDay is not null
            || offer.Template.InitialSealed || offer.Template.InitialAvatarSocketCount!=0 || offer.Template.InitialAvatarSocketType!=0
            || offer.Template.InitialAvatarSocketLayout is not null)
            throw new InvalidDataException("Cash avatar product, model, ability or complete resource proof is unavailable");
    }

    public static LocalSpecialAssetGrant Grant(LocalCashAvatarOffer offer,uint? qualitySeed=null)
    {
        if(offer.PurchaseModel!=PermanentModel)throw new InvalidDataException("Timed cash avatar requires the cart's frozen purchase time");
        return Grant(offer,DateTimeOffset.UtcNow,qualitySeed);
    }

    public static LocalSpecialAssetGrant Grant(LocalCashAvatarOffer offer,DateTimeOffset purchaseTime,uint? qualitySeed=null)
    {
        RequireOffer(offer);
        if(purchaseTime.ToUnixTimeSeconds()<=0)throw new InvalidDataException("Cash avatar purchase time is invalid");
        // Share the existing complete special-asset factory: Core11 is the selected
        // ability, Core56/ExpiresAt freeze one absolute deadline, and only the
        // prepared asset transaction allocates the instance and detail identities.
        var product=new LocalAvatarBoxProduct(offer.Template,ImmutableDictionary<byte,ushort>.Empty.Add(offer.AbilityId,offer.Template.UsableJobs))
            {Model=offer.PurchaseModel,ResourcePeriod=offer.Template.RelativeLifetimeSeconds/86400};
        return LocalGiftSpecialRewards.Avatar(product,offer.AbilityId,purchaseTime,qualitySeed);
    }

    public static LocalGameplayProfile Append(LocalGameplayProfile before,ImmutableArray<LocalCashAvatarOffer> offers)
    {
        if(offers.IsDefaultOrEmpty || offers.Length>255)throw new InvalidDataException("Cash avatar purchase batch is invalid");
        return LocalSpecialAssetsRules.PlanGrant(before,offers.Select(offer=>Grant(offer)).ToImmutableArray());
    }

    public static LocalGameplayProfile Append(LocalGameplayProfile before,ImmutableArray<LocalCashAvatarOffer> offers,DateTimeOffset purchaseTime)
    {
        if(offers.IsDefaultOrEmpty || offers.Length>255)throw new InvalidDataException("Cash avatar purchase batch is invalid");
        return LocalSpecialAssetsRules.PlanGrant(before,offers.Select(offer=>Grant(offer,purchaseTime)).ToImmutableArray());
    }
}
