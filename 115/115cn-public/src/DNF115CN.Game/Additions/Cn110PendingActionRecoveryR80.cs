using System;
using System.Threading;

namespace DNF115CN.Game.Protocol;

internal static class Cn110PendingActionRecoveryR80
{
    public static bool IsDisconnectedRecipient(
        OperationCanceledException error,
        GameConnectionState recipient,
        CancellationToken operation)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(recipient);
        return !operation.IsCancellationRequested && recipient.Disconnected.IsCancellationRequested;
    }
}
