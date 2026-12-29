namespace DNF115CN.Persistence;

public sealed record InventoryConsumption(InventoryItemRecord Before, byte[]? Remaining);
