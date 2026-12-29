namespace DNF115CN.Persistence;

public sealed record SkinUnlock(uint Skin, bool AccountWide, long ExpiresAt = 0, uint[]? AdditionalSkins = null, long NowSeconds = 0)
{
    // A replayed fixed-end ticket must not turn into a rolling renewal just
    // because it is used again a few seconds later with another receipt.
    public bool PreserveActiveTerm { get; init; }
}
