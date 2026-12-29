namespace DNF115CN.Persistence;

public sealed record EquipmentReplacement(InventoryItemRecord Before, byte[]? After)
{
	public byte[]? Fusion { get; init; }
}
