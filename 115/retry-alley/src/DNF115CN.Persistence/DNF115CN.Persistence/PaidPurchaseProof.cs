namespace DNF115CN.Persistence;

public sealed record PaidPurchaseProof(long Account, long Character, string OperationKey, string Fingerprint, uint Commodity, uint Quantity, int Price, string CreatedAt, string Evidence);
