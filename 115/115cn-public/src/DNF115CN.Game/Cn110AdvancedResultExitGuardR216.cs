#nullable enable
using System;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Keeps a native result-exit request on the same selected character and
/// connection that received the complete result projection.  The in-memory
/// delivered flag intentionally resets on reconnect, forcing the new client to
/// request/replay its result before it can leave; durable rewards remain owned
/// by each special-dungeon run store.
/// </summary>
internal static class Cn110AdvancedResultExitGuardR216
{
    public static bool CanExit(
        GameConnectionState connection,
        long account,
        long character,
        long expectedConnection,
        string runId,
        long attempt,
        bool resultDelivered)
    {
        if (!resultDelivered || string.IsNullOrWhiteSpace(runId) || attempt <= 0 ||
            expectedConnection <= 0 || connection.ConnectionId != expectedConnection ||
            connection.Disconnected.IsCancellationRequested)
            return false;
        LogicalSession.IdentityStamp identity = connection.Session.ReadIdentity();
        return identity.Account == account && identity.Character == character &&
            connection.Session.Owns(identity);
    }
}
