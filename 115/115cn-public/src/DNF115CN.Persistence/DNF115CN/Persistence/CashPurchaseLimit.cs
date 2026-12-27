namespace DNF115CN.Persistence;

public sealed record CashPurchaseLimit(bool AccountWide, string Window, int Maximum, uint Quantity)
{
    public uint? CounterItem { get; init; }
    public NpcCarryPeriod? Carry { get; init; }
}
