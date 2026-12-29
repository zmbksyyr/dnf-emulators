namespace DNF115CN.Persistence;

public sealed record InventoryStackUpdate(InventoryItemRecord Before, byte[] After);
