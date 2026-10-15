using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalCashAvatarOffer(uint Commodity,LocalSpecialTemplate Template,byte AvatarFlag,
    byte AbilityId,byte PurchaseModel,uint Cera);

public interface ILocalCashAvatarCatalog
{
    LocalAvatarBoxDefinition? FindBox(uint template)=>null;
    LocalCashAvatarOffer Resolve(LocalCharacter character,uint commodity,byte avatarFlag,byte abilityId,byte purchaseModel);
}

/// <summary>Permanent, socket-free avatars. The native core durability field stores the selected ability ID.</summary>
public static class LocalCashAvatarRules
{
    public const byte PermanentModel=3;

    public static void RequireOffer(LocalCashAvatarOffer offer)
    {
        if(offer.Commodity is 0 or uint.MaxValue || offer.AvatarFlag!=0 || offer.AbilityId==byte.MaxValue
            || offer.PurchaseModel!=PermanentModel || offer.Cera is 0 or >int.MaxValue
            || offer.Template.Kind!=LocalSpecialItemKind.Avatar || !LocalSpecialAssetsRules.ValidTemplate(offer.Template))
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
