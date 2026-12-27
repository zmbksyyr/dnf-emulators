namespace DNF115CN.Persistence;

public sealed record InventoryGrant(uint Item, ItemAddress PreferredAddress, byte[] State);
