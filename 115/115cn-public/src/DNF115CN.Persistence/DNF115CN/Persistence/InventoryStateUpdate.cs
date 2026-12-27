namespace DNF115CN.Persistence;

public sealed record InventoryStateUpdate(long Instance, byte[] Expected, byte[] Replacement);
