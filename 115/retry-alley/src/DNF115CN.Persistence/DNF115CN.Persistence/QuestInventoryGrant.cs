namespace DNF115CN.Persistence;

public sealed record QuestInventoryGrant(ItemAddress Address, byte[] State, byte[] Sockets, byte[] Auxiliary);
