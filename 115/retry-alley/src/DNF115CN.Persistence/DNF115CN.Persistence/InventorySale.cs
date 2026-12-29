namespace DNF115CN.Persistence;

public sealed record InventorySale(InventoryItemRecord Before, byte[]? Remaining);
