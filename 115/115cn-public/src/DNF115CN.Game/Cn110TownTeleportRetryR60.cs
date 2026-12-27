#nullable enable
using System;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Keeps a C2262 world-map departure pending until a valid C36 destination is
/// committed.  Malformed or rejected C36 frames may then be retried without a
/// second departure request and without losing the original cosmetic id.
/// </summary>
internal static class Cn110TownTeleportRetryR60
{
    internal static (long Character, uint Cosmetic)? Capture(
        GameConnectionState connection, int operation, long character)
    {
        if (operation != 36 ||
            connection.PendingTownTeleport is not { } pending ||
            pending.Character != character)
            return null;
        return pending;
    }

    internal static bool Commit(
        GameConnectionState connection,
        (long Character, uint Cosmetic)? captured,
        long character)
    {
        if (captured is not { } expected || expected.Character != character)
            return false;
        if (connection.PendingTownTeleport is not { } current || current != expected)
            return false;
        connection.PendingTownTeleport = null;
        return true;
    }

    internal static bool Cancel(
        GameConnectionState connection,
        (long Character, uint Cosmetic)? captured,
        long character)
    {
        if (captured is not { } expected || expected.Character != character)
            return false;
        if (connection.PendingTownTeleport is not { } current || current != expected)
            return false;
        connection.PendingTownTeleport = null;
        return true;
    }
}
