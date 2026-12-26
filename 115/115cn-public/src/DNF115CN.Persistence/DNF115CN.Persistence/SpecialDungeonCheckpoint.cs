using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record SpecialDungeonCheckpoint(string RunId, string Content, string RulesHash, long ExpectedRevision, byte[] Payload, bool Closed = false)
{
	public bool ReserveEntryUsage { get; set; }
	public bool RefundEntryUsage { get; set; }
	public bool ActivateMembers { get; set; }

	public IReadOnlyList<SpecialDungeonOwner> ReleasedOwners { get; set; } = Array.Empty<SpecialDungeonOwner>();
}
