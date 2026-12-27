namespace DNF115CN.Persistence;

public sealed record EquipmentRelocation(InventoryItemRecord Before, ItemAddress Destination, byte[]? AfterState = null);
