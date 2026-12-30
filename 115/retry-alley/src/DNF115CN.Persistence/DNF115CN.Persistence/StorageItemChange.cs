namespace DNF115CN.Persistence;

public sealed record StorageItemChange(long Instance, InventoryItemRecord? After);
