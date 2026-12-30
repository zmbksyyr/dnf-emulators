using System;

namespace DNF115CN.Persistence;

// Account quota only; no item, currency or ledger rows are minted on rollover.
public sealed record NpcMonthlyCarry(DateOnly FirstMonth, int Ceiling);

public sealed record CashPurchaseLimit(bool AccountWide, string Window, int Maximum, uint Quantity, uint? LimitCommodity = null)
{
    public NpcMonthlyCarry? Carry { get; init; }
}
