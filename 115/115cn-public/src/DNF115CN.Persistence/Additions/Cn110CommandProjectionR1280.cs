#nullable enable
using System;

namespace DNF115CN.Persistence;

public sealed partial class SqliteStorageStore
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1280(string key, string family,
        long account, long character, ReadOnlySpan<byte> request, long now)
        => Cn110CommandProjectionR1240.Prepare(factory, key, family, account, character, request, now);
    public int AdvanceProjectionR1280(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}

public sealed partial class Cn110DailyGiftR47
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1280(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => Cn110CommandProjectionR1240.Prepare(factory, key, "daily-gift", account, character, request, now);
    public int AdvanceProjectionR1280(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}
