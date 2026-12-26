#nullable enable
using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Storage
{
    internal Cn110CommandProjectionStateR1240 PrepareProjectionR1280(string key, string family,
        long account, long character, ReadOnlySpan<byte> request, long now)
        => store.PrepareProjectionR1280(key, family, account, character, request, now);
    internal int AdvanceProjectionR1280(string key, long account, long character, int stage, long now)
        => store.AdvanceProjectionR1280(key, account, character, stage, now);
}

public sealed partial class Cn110VaultMoveReplayR128
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1280(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => storage.PrepareProjectionR1280(key, "vault-move", account, character, request, now);
    public int AdvanceProjectionR1280(string key, long account, long character, int stage, long now)
        => storage.AdvanceProjectionR1280(key, account, character, stage, now);
}

public sealed partial class Cn110ItemLockReplayR129
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1280(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => storage.PrepareProjectionR1280(key, "item-lock", account, character, request, now);
    public int AdvanceProjectionR1280(string key, long account, long character, int stage, long now)
        => storage.AdvanceProjectionR1280(key, account, character, stage, now);
}
