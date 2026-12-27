using System;

namespace DNF115CN.Game.Protocol;

public sealed record GmProgressionRequest(long AccountId, Guid RequestId, string Revision, int Value = 0, int Awakening = 0, long[]? Instances = null, long[]? MailIds = null);
