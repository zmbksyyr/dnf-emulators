using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

// Native 109e320 and 10cb000: a top-up range may also accept new stacks.
public static class Cn110StackPlacement
{
    public static Cn115StackGrantPlanner.Grant GroundRange(Cn115StackGrantPlanner.Grant grant,
        Cn115BootstrapOptions options, bool quickSlotFallback)
    {
        if (!quickSlotFallback || grant.Space != 0 || grant.TopUpFirst != 3 || grant.TopUpLast != 8 ||
            grant.FirstSlot != options.ShopConsumableFirstSlot || grant.LastSlot != options.ShopConsumableLastSlot)
            return grant;
        return grant with
        {
            FirstSlot = 3, LastSlot = 8,
            TopUpFirst = grant.FirstSlot, TopUpLast = grant.LastSlot,
            CreateInTopUpRange = true
        };
    }

    public static void AllocateRange(short first, short last, Cn115StackGrantPlanner.Grant grant,
        IReadOnlyDictionary<ItemAddress, InventoryItemRecord> occupied,
        Dictionary<ItemAddress, CashShopDelivery> inserted, ref uint remaining)
    {
        for (int slot = first; slot <= last && remaining != 0; slot++)
        {
            var address = new ItemAddress(grant.Space, checked((short)slot));
            if (occupied.ContainsKey(address) || inserted.ContainsKey(address)) continue;
            uint amount = Math.Min(remaining, grant.StackLimit);
            byte[] state = grant.State.ToArray();
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(state, address.Slot);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), amount);
            inserted.Add(address, new CashShopDelivery(grant.Item, address, state, [], []));
            remaining -= amount;
        }
    }
}
