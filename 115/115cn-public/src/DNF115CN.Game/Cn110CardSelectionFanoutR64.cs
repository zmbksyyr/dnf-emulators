using System;
using System.Threading;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

internal static class Cn110CardSelectionFanoutR64
{
    public static bool IsDisconnectedRecipient(
        OperationCanceledException error,
        GameConnectionState recipient,
        CancellationToken request)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(recipient);
        return !request.IsCancellationRequested
            && recipient.Disconnected.IsCancellationRequested;
    }
}
