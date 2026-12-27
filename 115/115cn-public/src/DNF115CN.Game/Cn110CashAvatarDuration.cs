#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Inventory
{
    internal uint CashAvatarExpiry(uint item, byte selection)
    {
        var source = content.FindEquipment(item) ?? throw new InvalidDataException("Missing avatar duration PVF");
        if (selection == 0 || Shape(item) != TownEquipmentCn115.Shape.Avatar)
            throw new InvalidDataException("Invalid avatar duration selection or item");
        if (ItemsNeverExpire) return 0;
        uint days = PvfAvatarDuration.Days(source, selection);
        if (days == 0) return 0;
        long deadline = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds() + days * 86400L;
        if (deadline <= 0 || deadline >= int.MaxValue)
            throw new InvalidDataException("Avatar purchase expiry exceeds the client timestamp range");
        return (uint)deadline;
    }

    // The principal reward is planned before any purchase bonuses, including a bonus of the same item.
    internal static void StampPurchasedAvatars(CashShopDelivery[] deliveries, uint item, uint count, uint deadline)
    {
        foreach (var row in deliveries)
        {
            if (row.Item != item || row.Address.Space != 1) continue;
            if (row.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(row.State.AsSpan(2)) != item)
                throw new InvalidDataException("Purchased avatar instance changed");
            BinaryPrimitives.WriteUInt32LittleEndian(row.State.AsSpan(Cn115ItemExpiration.Offset), deadline);
            if (--count == 0) return;
        }
        throw new InvalidDataException("Missing purchased avatar instances");
    }
}
