namespace DNF115CN.Persistence;

public sealed record CashPurchaseLimit(bool AccountWide, string Window, int Maximum, uint Quantity);
