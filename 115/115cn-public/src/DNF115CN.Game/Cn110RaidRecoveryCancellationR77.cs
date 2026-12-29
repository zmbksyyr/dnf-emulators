#nullable enable
using System;
using System.Threading;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Separates a target connection's cancellation from cancellation of the
/// server reconciliation operation.  Only the former may leave a committed
/// per-member delivery queued while the loop continues.
/// </summary>
internal static class Cn110RaidRecoveryCancellationR77
{
    internal static bool IsTargetDisconnect(
        RaidBattle.Participant member,
        OperationCanceledException error,
        CancellationToken operation)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(error);
        return !operation.IsCancellationRequested &&
               member.Connection.Disconnected.IsCancellationRequested;
    }
}
