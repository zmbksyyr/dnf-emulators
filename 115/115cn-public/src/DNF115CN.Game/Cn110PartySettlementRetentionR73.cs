using System;
using System.Threading;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

internal static class Cn110PartySettlementRetentionR73
{
    public static bool IsDisconnectedRecipient(
        OperationCanceledException error,
        GameConnectionState recipient,
        CancellationToken operation)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(recipient);
        return !operation.IsCancellationRequested
            && recipient.Disconnected.IsCancellationRequested;
    }
}
