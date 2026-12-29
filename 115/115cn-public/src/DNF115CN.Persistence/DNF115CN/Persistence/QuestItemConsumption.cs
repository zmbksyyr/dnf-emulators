namespace DNF115CN.Persistence;

public sealed record QuestItemConsumption(InventoryItemRecord Expected, byte[]? RemainingState = null);
