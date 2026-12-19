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
        if(!row.Template.InitialSealed||row.Attributes.Binding!=1||fromList!=3&&toList!=3)return row;
        return row with {Attributes=row.Attributes with {Binding=0},Raw119=row.Raw119.SetItem(13,(byte)0)};
    }

    public static LocalSpecialAsset Position(LocalSpecialAsset row,byte fromList,byte toList)
    {
        if(!row.Template.InitialSealed||row.Attributes.Binding!=1||fromList!=3&&toList!=3)return row;
        return row with {Attributes=row.Attributes with {Binding=0},Core153=row.Core153.SetItem(13,(byte)0)};
    }
}
