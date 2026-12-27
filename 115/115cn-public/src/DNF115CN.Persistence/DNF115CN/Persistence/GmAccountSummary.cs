namespace DNF115CN.Persistence;

public sealed record GmAccountSummary(long AccountId, string AccountName, string CreatedAt, string? LastLogin, bool Disabled, int Characters, long CashBalance);
