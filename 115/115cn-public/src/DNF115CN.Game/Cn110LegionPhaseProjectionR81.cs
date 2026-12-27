using System;
using System.Threading;

namespace DNF115CN.Game.Protocol;

internal static class Cn110LegionPhaseProjectionR81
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
