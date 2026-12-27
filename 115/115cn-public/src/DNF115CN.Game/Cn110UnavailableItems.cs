#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110UnavailableItems
{
    public const byte PreservedSpace = 254;
    public sealed record Result(int Preserved, int Restored);

    // Native 1.1.0 RVA 11378e0 stores unavailable rows in space FE, then restores
    // RVAs 11384e0/1138510 select source spaces 0/FE without testing a source slot.
    // Relocate supplies an ownership/CAS checked transaction; no item row is deleted.
    public static Result Reconcile(SqliteInventoryStore store, CharacterRecord character,
        Func<InventoryItemRecord, bool> unavailable,
        Func<InventoryItemRecord, Cn115ShopInventory.SlotRange?> restoreRange)
    {
        var items = store.List(character.AccountId, character.Id);
        var occupied = items.Select(item => item.Address).ToHashSet();
        var moves = new List<(InventoryItemRecord Item, ItemAddress Destination)>();
        int preserved = 0, restored = 0, nextPreservedSlot = 0;
        foreach (var item in items.Where(item => item.Item > 2))
        {
            bool overflow = item.Address.Space == 1 && item.Address.Slot >= Cn110AvatarExpansion.MaximumCount;
            if (!overflow && !(item.Address.Space == 0 && unavailable(item))) continue;
            if (overflow && restoreRange(item) is { Space: 1 } avatar &&
                Free(1, avatar.First, avatar.Last) is short avatarSlot)
            {
                Move(item, new(1, avatarSlot)); restored++;
                continue;
            }
            var slot = Free(PreservedSpace, nextPreservedSlot, short.MaxValue);
            if (slot == null) break;
            nextPreservedSlot = slot.Value + 1;
            Move(item, new(PreservedSpace, slot.Value)); preserved++;
        }
        foreach (var item in items.Where(item => item.Address.Space == PreservedSpace))
        {
            var range = restoreRange(item);
            if (range is not { } target || target.Space is not (0 or 1 or 7) || target.First < (target.Space == 0 ? 3 : 0) || target.Last < target.First) continue;
            var slot = Free(target.Space, target.First, target.Last);
            if (slot == null) continue; // Retain the row until space becomes available.
            Move(item, new(target.Space, slot.Value)); restored++;
        }
        if (moves.Count != 0 && !store.Relocate(character.AccountId, character.Id, moves))
            throw new InvalidDataException("Inventory changed during unavailable-item reconciliation; retry the snapshot");
        return new(preserved, restored);

        short? Free(byte space, int first, int last)
        {
            for (int slot = first; slot <= last; slot++)
                if (!occupied.Contains(new(space, checked((short)slot)))) return (short)slot;
            return null;
        }
        void Move(InventoryItemRecord item, ItemAddress destination)
        {
            moves.Add((item, destination)); occupied.Remove(item.Address); occupied.Add(destination);
        }
    }
}
