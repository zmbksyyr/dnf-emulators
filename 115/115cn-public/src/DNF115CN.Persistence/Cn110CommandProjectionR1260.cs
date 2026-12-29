#nullable enable
using System;

namespace DNF115CN.Persistence;

public sealed partial class Cn110FriendGiftStoreR124
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1260(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => Cn110CommandProjectionR1240.Prepare(factory, key, "friend-gift", account, character, request, now);
    public int AdvanceProjectionR1260(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}

public sealed partial class Cn110ScriptShopStoreR122
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1260(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => Cn110CommandProjectionR1240.Prepare(factory, key, "script-shop", account, character, request, now);
    public int AdvanceProjectionR1260(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}

public sealed partial class Cn110GuildR28
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1260(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => Cn110CommandProjectionR1240.Prepare(factory, key, "guild-command", account, character, request, now);
    public int AdvanceProjectionR1260(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}

public sealed partial class Cn110PlayTasksR28
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1260(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => Cn110CommandProjectionR1240.Prepare(factory, key, "play-task-command", account, character, request, now);
    public int AdvanceProjectionR1260(string key, long account, long character, int stage, long now)
        => Cn110CommandProjectionR1240.Advance(factory, key, account, character, stage, now);
}
