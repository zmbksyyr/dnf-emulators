namespace DNF115CN.Persistence;

public sealed record InventoryUseCooldown(string Key, long NowMilliseconds, long UntilMilliseconds)
{
    /// <summary>Optional live cooldown clock. Validated writes evaluate once after the write lock
    /// and receipt lookup, retaining Until-Now as duration; legacy callers keep supplied timestamps.</summary>
    public System.Func<long>? CurrentUnixMilliseconds { get; init; }
}
