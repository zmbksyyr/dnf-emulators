using System;
using System.Threading;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

internal static class Cn110PartyProjectionIsolationR62
{
    public static bool IsRecipientDisconnect(
        OperationCanceledException error,
        GameConnectionState recipient,
        CancellationToken operation)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(recipient);

        // A server stop or caller cancellation still aborts the whole operation.  Only a
        // cancellation that belongs to the current recipient may be isolated so that one
        // disconnected member cannot prevent projections to the remaining party members.
        return !operation.IsCancellationRequested
            && recipient.Disconnected.IsCancellationRequested;
    }
}
