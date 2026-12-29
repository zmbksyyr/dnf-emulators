namespace DNF115CN.Persistence;

public sealed record ExplorerPurchaseRule(byte Shop, uint Item, uint Price, uint Limit, long RequiredExperience);
