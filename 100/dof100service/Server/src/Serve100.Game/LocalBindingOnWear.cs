namespace Serve100.Game;

// A sealed item is unsealed by the first actual equip. The binding flag is
// stored both in the typed attributes and at raw offset 13; both copies must
// change together so bag/worn projections and reload see the same state.
public static class LocalBindingOnWearRules
{
    // The sealed/unsealed flag is mutable instance state, not a different
    // frozen asset identity. Normalize both copies for conservation checks.
    public static LocalItemAsset FrozenIdentity(LocalItemAsset row)
        =>row.Template.InitialSealed&&row.Attributes.Binding is 0 or 1
            &&row.Raw119.Length==119&&row.Raw119[13] is 0 or 1
            ?row with {Attributes=row.Attributes with {Binding=0},Raw119=row.Raw119.SetItem(13,(byte)0)}:row;
    public static LocalItemAsset Position(LocalItemAsset row,byte fromList,byte toList)
    {
        if(fromList!=3&&toList!=3)return row;
        return Unseal(row);
    }

    public static LocalSpecialAsset Position(LocalSpecialAsset row,byte fromList,byte toList)
    {
        if(fromList!=3&&toList!=3)return row;
        return Unseal(row);
    }

    // 封装称号的解封确认由客户端根据物品栏封装位触发，首次穿戴再统一清除。
    public static LocalItemAsset Acquire(LocalItemAsset row)
        =>row.Template is {Kind:LocalItemKind.Equipment,WornSlotIsNative:true,WornSlot:13,InitialSealed:true}
            ?row:Unseal(row);

    public static LocalItemAsset Unseal(LocalItemAsset row)
        =>row.Template.InitialSealed&&row.Attributes.Binding==1&&row.Raw119.Length==119
            ?row with {Attributes=row.Attributes with {Binding=0},Raw119=row.Raw119.SetItem(13,(byte)0)}:row;

    public static LocalWeaponAsset Unseal(LocalWeaponAsset row)
        =>row.FrozenTemplate?.InitialSealed==true&&row.Attributes is {Binding:1} attributes&&row.Raw119.Length==119
            ?row with {Attributes=attributes with {Binding=0},Raw119=row.Raw119.SetItem(13,(byte)0)}:row;

    public static LocalSpecialAsset Unseal(LocalSpecialAsset row)
        =>row.Template.InitialSealed&&row.Attributes.Binding==1&&row.Core153.Length==153
            ?row with {Attributes=row.Attributes with {Binding=0},Core153=row.Core153.SetItem(13,(byte)0)}:row;
}
