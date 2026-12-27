namespace DNF115CN.Persistence;

public sealed record AdventureCheckpoint(string RunId, long ExpectedRevision, byte[] Payload, bool Closed = false)
{
    // Entry-only: one ticket, identical initial snapshot, independent revisions thereafter.
    [System.Text.Json.Serialization.JsonIgnore]
    public SpecialDungeonOwner[]? EntryGuests { get; init; }
}
