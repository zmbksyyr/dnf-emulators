namespace DNF115CN.Persistence;

/// <summary>Progress to apply in the same transaction as a one-time inventory use.</summary>
public sealed record CharacterProgressUpdate(byte Level, long Experience)
{
    /// <summary>Optional compare-and-swap snapshot; both fields must be supplied together.</summary>
    public byte? ExpectedLevel { get; init; }
    public long? ExpectedExperience { get; init; }
}
