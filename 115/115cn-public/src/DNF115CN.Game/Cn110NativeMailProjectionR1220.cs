#nullable enable
using System;
using System.Collections.Generic;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Mail
{
    public Cn110NativeMailReplayStateR1220 PrepareNativeReplayR1220(
        string operationKey, long account, long character, IReadOnlyList<long> ids,
        ReadOnlySpan<byte> request, long now)
        => store.PrepareNativeMailReplayR1220(operationKey, account, character, ids, request, now);

    public bool CompleteNativeReplayR1220(string operationKey, long account, long character, long now)
        => store.CompleteNativeMailReplayR1220(operationKey, account, character, now);

    public bool ReleaseNativeReplayR1220(string operationKey, long account, long character)
        => store.ReleaseNativeMailReplayR1220(operationKey, account, character);

    public int AdvanceNativeReplayR1220(string operationKey, long account, long character, int stage, long now)
        => store.AdvanceNativeMailReplayR1220(operationKey, account, character, stage, now);
}
