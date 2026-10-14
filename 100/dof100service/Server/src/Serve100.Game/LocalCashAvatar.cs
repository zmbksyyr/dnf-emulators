using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalCashAvatarOffer(uint Commodity,LocalSpecialTemplate Template,byte AvatarFlag,
    byte AbilityId,byte PurchaseModel,uint Cera);

public interface ILocalCashAvatarCatalog
{
    LocalCashAvatarOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel);
}

/// <summary>The observed permanent coat purchase. The native avatar reuses core durability for its selected ability.</summary>
public static class LocalCashAvatarRules
{
    public const uint Commodity=140743;
    public const uint TemplateId=401500095;
    public const byte AbilityId=9;
    public const byte PermanentModel=3;
    public const uint Cera=2970;
    public const string TemplateResourceHash="6B66A22F7A640B8CA60B2BA4EAD04320929F2B720E16F5BD0F3A4C759254CE39";

    public static void RequireOffer(LocalCashAvatarOffer offer)
    {
        if(offer.Commodity!=Commodity || offer.AvatarFlag!=0 || offer.AbilityId!=AbilityId
            || offer.PurchaseModel!=PermanentModel || offer.Cera!=Cera || offer.Template is not
                {TemplateId:TemplateId,Kind:LocalSpecialItemKind.Avatar,WornSlot:3,MinimumLevel:1,MaximumDurability:45}
            || offer.Template.UsableJobs!=((1<<0)|(1<<9))
            || !string.Equals(offer.Template.ResourceHash,TemplateResourceHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Cash avatar product, model, ability or complete resource proof is unavailable");
    }

    public static LocalSpecialAssetGrant Grant(LocalCashAvatarOffer offer,uint? qualitySeed=null)
    {
        RequireOffer(offer);
        uint seed=qualitySeed??(uint)RandomNumberGenerator.GetInt32(1,999999999);
        if(seed is 0 or >=999999999)throw new InvalidDataException("Cash avatar quality seed is invalid");
        var core=new byte[153];
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),offer.Template.TemplateId);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),seed);
        // AF044 native: core+0B -> temporary+28 -> ModifierGroup+518 -> ability map+500.
        BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11),offer.AbilityId);
        return new(offer.Template,new(seed,offer.AbilityId),core.ToImmutableArray(),new(Guid.Empty,[],[],0));
    }

    public static LocalGameplayProfile Append(LocalGameplayProfile before,ImmutableArray<LocalCashAvatarOffer> offers)
    {
        if(offers.IsDefaultOrEmpty || offers.Length>255)throw new InvalidDataException("Cash avatar purchase batch is invalid");
        return LocalSpecialAssetsRules.PlanGrant(before,offers.Select(offer=>Grant(offer)).ToImmutableArray());
    }
}
