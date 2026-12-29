using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>内辅批量出售、分解宠物栏里的宠物装备。只碰没穿戴、没锁定、没附魔、没限时、没开封过的。</summary>
public static class LocalPetArtifactTrade
{
    public const byte List=7;
    public static bool Untouched(LocalSpecialAsset row)
        =>row.Template.Kind==LocalSpecialItemKind.PetArtifact&&row.Location==List&&row.InstanceId!=Guid.Empty
            &&row.Attributes is {Locked:false,NativeSortLocked:false,Enchantment:0,ExpiresAt:null}
            &&(!row.Template.InitialSealed||row.Attributes.Binding!=0);
    public static LocalSpecialAsset Require(LocalCharacter character,ushort slot)
        =>character.Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.Location==List&&row.Slot==slot&&Untouched(row))
            ??throw new InvalidDataException("Pet equipment source is absent or protected");
    public static LocalCharacter Remove(LocalCharacter character,ImmutableArray<Guid> artifacts)
    {
        if(artifacts.IsDefaultOrEmpty)return character;
        var state=character.Gameplay.SpecialAssets;
        var kept=state.Items.Where(row=>!artifacts.Contains(row.InstanceId)).ToImmutableArray();
        if(artifacts.Distinct().Count()!=artifacts.Length||state.Items.Length-kept.Length!=artifacts.Length)
            throw new InvalidDataException("Pet equipment source changed");
        return character with {Gameplay=character.Gameplay with {SpecialAssets=state with {Items=kept}}};
    }
    /// <summary>核对提交的角色恰好只少了这些宠物装备，再还原回去走其余的通用核对。</summary>
    public static LocalCharacter Restore(LocalCharacter next,LocalCharacter before,ImmutableArray<Guid> artifacts)
    {
        foreach(var id in artifacts)
            if(before.Gameplay.SpecialAssets.Items.SingleOrDefault(row=>row.InstanceId==id) is not {} row||!Untouched(row))
                throw new InvalidDataException("Pet equipment source is absent or protected");
        if(!LocalSpecialAssetsRules.SameState(Remove(before,artifacts).Gameplay.SpecialAssets,next.Gameplay.SpecialAssets))
            throw new InvalidDataException("Pet equipment trade changed unrelated special assets");
        return next with {Gameplay=next.Gameplay with {SpecialAssets=before.Gameplay.SpecialAssets}};
    }
}
