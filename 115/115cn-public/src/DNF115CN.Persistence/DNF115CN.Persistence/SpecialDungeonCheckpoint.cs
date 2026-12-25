using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record SpecialDungeonCheckpoint(string RunId, string Content, string RulesHash, long ExpectedRevision, byte[] Payload, bool Closed = false)
{
	public IReadOnlyList<SpecialDungeonOwner> ReleasedOwners { get; init; } = Array.Empty<SpecialDungeonOwner>();
}
