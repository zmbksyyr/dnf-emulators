#nullable enable
using System;
using System.Buffers.Binary;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Preserves historical script dates while enforcing actual saved instance deadlines.</summary>
public static class Cn115ItemLifetimes
{
    public static bool ShouldRemove(InventoryItemRecord item, PvfContentRecord source,
        Cn115LocalActivityCalendar calendar, DateTimeOffset now)
    {
        // Inventory addresses are authoritative. Moving an instance may preserve its original
        // slot inside the saved CN212 core. Archive and restore retain those bytes verbatim.
        if (source.Id != item.Item || item.State.Length != 212 || item.Sockets.Length != 0 ||
            item.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item ||
            item.Fusion is { Length: > 0 } || item.AvatarSuffix != 0)
            return false;
        uint deadline = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(Cn115ItemExpiration.Offset));
        if (deadline is 0 or uint.MaxValue || deadline > now.ToUnixTimeSeconds()) return false;
        var rule = PvfStackableInventoryRules.Read(source);
        // [SERVER_POLICY] Never discard a stored row solely because its timestamp repeats
        // the old authored cutoff. An independent instance deadline remains effective.
        return calendar.IsItemExpired(item.State, rule.ExpirationLocal, now);
    }
}
