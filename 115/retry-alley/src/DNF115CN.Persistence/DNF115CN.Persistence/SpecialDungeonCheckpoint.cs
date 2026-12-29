using System;
using System.Collections.Generic;

namespace DNF115CN.Persistence;

public sealed record SpecialDungeonCheckpoint(string RunId, string Content, string RulesHash, long ExpectedRevision, byte[] Payload, bool Closed = false)
{
	// In-memory only: the result transaction evaluates time-sensitive grants under its write lock.
	[System.Text.Json.Serialization.JsonIgnore]
	public Func<(long Unix, IReadOnlyList<SpecialDungeonActivityGrant> Grants)>? ActivityAtCommit { get; init; }

	[System.Text.Json.Serialization.JsonIgnore]
    public SpecialDungeonMissionClear? MissionClear { get; init; }

    // Transient eligibility can be stricter than the main mission participant list.
    [System.Text.Json.Serialization.JsonIgnore]
#nullable enable annotations
    public SpecialDungeonMissionClear? PassClear { get; init; }
#nullable restore annotations

    [System.Text.Json.Serialization.JsonIgnore]
    public Weekly96CompletedFloor? Weekly96Floor { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Weekly96CompletedContent> Weekly96Content { get; init; } = Array.Empty<Weekly96CompletedContent>();

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Weekly96CompletedRaid> Weekly96Raids { get; init; } = Array.Empty<Weekly96CompletedRaid>();

    public IReadOnlyList<SpecialDungeonOwner> ReleasedOwners { get; init; } = Array.Empty<SpecialDungeonOwner>();
}
