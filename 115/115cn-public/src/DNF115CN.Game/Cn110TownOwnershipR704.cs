#nullable enable
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

internal static class Cn110TownOwnershipR704
{
    internal readonly record struct Lease(
        LogicalSession.IdentityStamp Identity,
        long Account,
        long Character,
        long Connection);

    internal static Lease Capture(GameConnectionState connection, long account, long character) =>
        new(connection.Session.ReadIdentity(), account, character, connection.ConnectionId);

    internal static bool Current(GameConnectionState connection, Lease lease) =>
        connection.ConnectionId == lease.Connection &&
        lease.Identity.Account == lease.Account && lease.Identity.Character == lease.Character &&
        connection.Session.Owns(lease.Identity) && !connection.Disconnected.IsCancellationRequested;
}
