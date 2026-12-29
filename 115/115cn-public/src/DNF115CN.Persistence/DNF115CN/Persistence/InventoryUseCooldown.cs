namespace DNF115CN.Persistence;

public sealed record InventoryUseCooldown(string Key, long NowMilliseconds, long UntilMilliseconds);
