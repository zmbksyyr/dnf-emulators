namespace DNF115CN.Persistence;

public sealed record QuestRewardRecord(uint Item, byte[] State, QuestInventoryGrant? Inventory = null, long Gold = 0L);
