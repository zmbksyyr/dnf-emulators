using System;

namespace DNF115CN.Persistence;

public sealed record ActivityStateGrant(int Event, string Edition, Func<string?, string?> Update, string? RecordKey = null, string? Fingerprint = null)
{
    /// <summary>Reject an existing row from another edition before applying this grant.</summary>
    public bool RequireMatchingEdition { get; init; }

    /// <summary>Permit only an empty object from this explicitly named prior edition.</summary>
    public string? EmptyMigrationEdition { get; init; }
}
