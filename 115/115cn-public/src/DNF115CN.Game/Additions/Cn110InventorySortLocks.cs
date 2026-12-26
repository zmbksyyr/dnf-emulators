using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110InventorySortLocks
{
    // Native 172c850 copies the entire core and writes byte 0x60.
    internal static bool Locked(byte[] core) => core.Length == 212 && core[96] != 0;
    internal static bool Worn(ItemAddress address) => address.Space == 3 ||
        address.Space == 47 && address.Slot is >= 200 and <= 208;

    internal static byte[] Set(byte[] core, bool enabled)
    {
        if (core.Length != 212) throw new InvalidDataException("Incomplete item state");
        byte[] updated = core.ToArray();
        updated[96] = enabled ? (byte)1 : (byte)0;
        return updated;
    }

    internal static short SortDestination(InventoryItemRecord item, short destination)
    {
        if (item.Address.Slot != destination && Locked(item.State))
            throw new InvalidDataException("Sort would move a locked item");
        return destination;
    }
}

public sealed partial class Cn115Storage
{
    internal StorageReceipt SetSortLock(CharacterRecord character, ItemAddress address, bool enabled, string key)
    {
        byte[] response = new byte[8];
        response[0] = 1;
        response[1] = address.Space;
        BinaryPrimitives.WriteInt16LittleEndian(response.AsSpan(2), address.Slot);
        byte[] identity = { (byte)(enabled ? 1 : 0), address.Space, response[2], response[3] };
        return store.Apply(character.AccountId, character.Id, key, identity, null, snapshot =>
        {
            if (address.Space is not (0 or 1 or 2 or 7 or 12 or 47 or 48 or 49) || address.Slot < 0 ||
                enabled && Cn110InventorySortLocks.Worn(address))
                throw new InvalidDataException("Unsupported sort lock address");
            var item = snapshot.Items.SingleOrDefault(i => i.Address == address)
                ?? throw new InvalidDataException("Sort lock target is empty");
            byte[] updated = Cn110InventorySortLocks.Set(item.State, enabled);
            StorageItemChange[] changes = item.State.AsSpan().SequenceEqual(updated) ? [] :
                [new StorageItemChange(item.Instance, item with { State = updated })];
            return new StoragePlan(changes, [], response);
        });
    }
}

public sealed partial class Cn115Inventory
{
    private byte[]? ProjectSortLockAndSeal(InventoryItemRecord item, ItemAddress destination)
    {
        byte[]? unsealed = UnsealWornOdd(item, destination);
        if (Cn110InventorySortLocks.Locked(item.State) &&
            (Cn110InventorySortLocks.Worn(item.Address) || Cn110InventorySortLocks.Worn(destination)))
            return Cn110InventorySortLocks.Set(unsealed ?? item.State, false);
        return unsealed;
    }
}
