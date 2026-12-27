#nullable enable
using System;
using System.Threading;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Identifies cancellation caused only by the current settlement recipient.
/// Server-operation cancellation must still stop the enclosing reconciliation.
/// </summary>
internal static class Cn110ModernRaidSettlementDeliveryR73
{
    internal static bool IsDisconnectedRecipient(
        OperationCanceledException error,
        GameConnectionState recipient,
        CancellationToken operation)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(recipient);
        return !operation.IsCancellationRequested &&
               recipient.Disconnected.IsCancellationRequested;
    }
}
