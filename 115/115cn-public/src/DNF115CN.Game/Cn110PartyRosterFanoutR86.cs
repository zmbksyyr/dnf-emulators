using System;
using System.IO;
using System.Threading;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// Keeps a failed party-roster recipient local to its fanout pass while
/// preserving the caller-visible transport failure used by roster replay.
/// </summary>
internal static class Cn110PartyRosterFanoutR86
{
    public static bool IsDisconnectedRecipient(
        OperationCanceledException error,
        GameConnectionState recipient,
        CancellationToken operation)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(recipient);
        return !operation.IsCancellationRequested &&
            recipient.Disconnected.IsCancellationRequested;
    }

    public static IOException DeferredFailure(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new IOException("One or more party roster recipients failed", error);
    }
}
