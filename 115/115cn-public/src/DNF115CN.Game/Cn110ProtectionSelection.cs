using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115UpgradeTickets
{
    private Protection? SelectProtection(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items,
        UpgradeTicketCn115.Request request, InventoryItemRecord source, byte level, bool automatic)
    {
        if (request.ProtectionSlot != -1)
        {
            var selected = items.SingleOrDefault(i => i.Address == new ItemAddress(0, request.ProtectionSlot))
                ?? throw new InvalidDataException("Missing selected protection ticket");
            return ReadProtection(character, selected, request, source, level)
                ?? throw new InvalidDataException("Selected protection ticket is not usable");
        }
        if (!automatic) return null;

        return items.Where(i => i.Address.Space == 0 && i.Instance != source.Instance)
            .Select(i => ReadProtection(character, i, request, source, level)).OfType<Protection>()
            .MinBy(p => p.Priority);
    }

    // Native 113ff00: new protection first, then earliest usable expiry, then lowest bag slot.
    public static (bool Regular, long Expiry, short Slot) ProtectionPriority(bool super, short slot,
        byte[] state, DateTime? fixedLocal, bool permanent)
    {
        long expiry = long.MaxValue;
        if (!permanent)
        {
            uint stored = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(Cn115ItemExpiration.Offset));
            if (stored is not (0 or uint.MaxValue)) expiry = stored;
            if (fixedLocal.HasValue)
            {
                var local = DateTime.SpecifyKind(fixedLocal.Value, DateTimeKind.Unspecified);
                expiry = Math.Min(expiry, new DateTimeOffset(local, TimeSpan.FromHours(8)).ToUnixTimeSeconds());
            }
        }
        return (!super, expiry, slot);
    }
}
