namespace DNF115CN.Persistence;

public sealed record ArmoryChange(uint Item, uint Expected, int Delta, uint Maximum, uint Required = 0u);
