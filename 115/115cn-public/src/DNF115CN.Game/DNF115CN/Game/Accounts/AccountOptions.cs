namespace DNF115CN.Game.Accounts;

public sealed record AccountOptions(bool AutoRegister, TokenMode TokenMode, string FixedToken, int SessionTtlMinutes, int LoginTicketTtlSeconds = 120);
