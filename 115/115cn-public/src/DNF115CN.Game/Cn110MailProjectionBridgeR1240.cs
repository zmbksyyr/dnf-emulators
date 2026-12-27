#nullable enable
using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn110MailReplayWireR126
{
    public Cn110CommandProjectionStateR1240 PrepareProjectionR1240(string key, long account, long character,
        ReadOnlySpan<byte> request, long now) => receipts.PrepareProjectionR1240(key, account, character, request, now);
    public int AdvanceProjectionR1240(string key, long account, long character, int stage, long now)
        => receipts.AdvanceProjectionR1240(key, account, character, stage, now);
}
