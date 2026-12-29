namespace DNF115CN.Persistence;

public sealed record StorageReceipt(bool Replayed, byte[] Response, StorageSnapshot Snapshot);
