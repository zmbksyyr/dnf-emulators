using System;

namespace DNF115CN.Persistence.Model;

public sealed record AccountRecord(long AccountId, string AccountName, string SaltHex, string HashHex, int Iterations, DateTimeOffset CreatedAt, DateTimeOffset? LastLogin, bool Disabled);
