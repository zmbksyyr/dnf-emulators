namespace DNF115CN.Persistence;

public sealed record CreatureExperienceGrant(long Instance, uint Item, uint Amount, uint Maximum)
{
    public InventoryItemRecord? ExpectedItem { get; init; }
}
