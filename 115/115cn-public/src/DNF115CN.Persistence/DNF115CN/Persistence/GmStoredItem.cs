namespace DNF115CN.Persistence;

public sealed record GmStoredItem(long Instance, uint Item, byte Space, short Slot, ushort Durability = 0);
