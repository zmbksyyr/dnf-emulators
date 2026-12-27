#nullable enable
using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Defensive recovery of persisted result-room monster slots.  A saved drop
/// may outlive a client/PVF refresh; malformed or stale slots must not abort
/// reconnect for the rest of the party.
/// </summary>
internal static class Cn110AdvancedResultRecoveryR59
{
    internal static bool TryActor(byte[][] records, int slot, out ushort actor)
    {
        actor = 0;
        if ((uint)slot >= (uint)records.Length)
            return false;
        byte[]? record = records[slot];
        if (record is null || record.Length < 8)
            return false;
        actor = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6, 2));
        return true;
    }

    internal static bool TryActor(byte[]? record, out ushort actor)
    {
        actor = 0;
        if (record is null || record.Length < 8)
            return false;
        actor = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6, 2));
        return true;
    }
}
