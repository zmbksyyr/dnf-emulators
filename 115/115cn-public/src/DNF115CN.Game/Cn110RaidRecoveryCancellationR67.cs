#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Distinguishes a target connection's cancellation from the server operation
/// cancellation. Only the former may be isolated while a persisted raid room
/// return or redelivery remains queued.
/// </summary>
internal static class Cn110RaidRecoveryCancellationR67
{
    internal static bool IsTargetDisconnect(
        RaidBattle.Participant member,
        OperationCanceledException _) =>
        member.Connection.Disconnected.IsCancellationRequested;
}
