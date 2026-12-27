using System;
using System.Threading;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

internal static class Cn110PartyRoomMoveIsolationR65
{
    public static bool IsDisconnectedRecipient(
        OperationCanceledException error,
        GameConnectionState recipient,
        CancellationToken movement)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(recipient);
        return !movement.IsCancellationRequested
            && recipient.Disconnected.IsCancellationRequested;
    }
}
