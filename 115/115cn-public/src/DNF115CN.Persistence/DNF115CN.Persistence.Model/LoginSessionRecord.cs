using System;

namespace DNF115CN.Persistence.Model;

public sealed record LoginSessionRecord(string Token, long AccountId, string AccountName, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, uint? ProcessId, DateTimeOffset? ChannelSeenAt, DateTimeOffset? RedeemedAt = null);
