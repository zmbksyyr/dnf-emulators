using System;

namespace DNF115CN.Game.Protocol;

public sealed record GmToolEdit(long AccountId, Guid RequestId, string Revision, long Value = 0L, int ListType = 0, int Slot = 0, uint ExpectedItemId = 0u, string? ExpectedRevision = null, long[]? MailIds = null);
