namespace DNF115CN.Game.Protocol;

public sealed record GmInventoryRow(long Instance, byte Space, short Slot, string Category, uint Item, string Name, string Kind, string Type, uint Quantity, uint Quality, byte Reinforce, uint ExpiresAt, long? AppearanceItem);
