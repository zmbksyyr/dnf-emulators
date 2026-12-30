namespace DNF115CN.Persistence;

public sealed record SpecialDungeonQuotaCredit(string Content, string Period, int Stage, string SpentCounter, string CreditCounter, int ExpectedSpent, int ExpectedCredit, int Amount, long ValidUntil);
