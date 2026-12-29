using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Buffers.Binary;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn110SpecialDungeonTransitions
{
    internal static PvfWeiyangDisjointCatalog.Reward OddDisjoint(Cn115Inventory inventory,
        PvfWeiyangDisjointCatalog? catalog, InventoryItemRecord source, PvfContentRecord definition)
    {
        var range = inventory.OddBagRange(source.Item);
        if (source.Address.Space != 47 || range is not { } slots || source.Address.Slot < slots.Item1 ||
            source.Address.Slot > slots.Item2 || catalog == null || PvfEquipmentRules.Read(definition)?.Type != "[odd]")
            throw new InvalidDataException("Personal Weiyang disjoint requires an unequipped jade in its own bag");
        return catalog.Quote(definition, source.State[13]);
    }

    internal static bool SaleAllowed(Cn115Inventory inventory, InventoryItemRecord item, PvfContentRecord definition)
    {
        if (item.State.Length != 212 || item.State[10] != 0 ||
            BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item) return false;
        if (item.Address.Space == 47)
            return inventory.OddBagRange(item.Item) is { } span && item.Address.Slot >= span.Item1 &&
                item.Address.Slot <= span.Item2 && PvfEquipmentRules.Read(definition)?.Type == "[odd]";
        return item.Address.Space == 48 && item.Address.Slot is >= 0 and < 100 &&
            PvfStackableInventoryRules.Read(definition).Type == "[compass]";
    }

    internal static EquipmentAccountGoldConsumption? SplitGold(InventoryCraftState state, uint cost, out uint carried)
    {
        carried = Math.Min(cost, state.Gold);
        uint rest = cost - carried;
        if (rest == 0) return null;
        if (state.AccountVault is not { Capacity: > 0 } vault || vault.Gold < rest)
            throw new InvalidDataException("Insufficient carried and account-vault compound gold");
        return new EquipmentAccountGoldConsumption(vault.Capacity, vault.Gold, rest);
    }

    internal static (EquipmentMaterialConsumption[] Bag, EquipmentMaterialConsumption[] Vault) CompoundMaterials(
        InventoryCraftState state, Cn115Storage? storage, PvfContentStore content, int selectedSlot, uint id,
        uint count, bool neverExpire)
    {
        if (selectedSlot is < -1 or > short.MaxValue || count == 0 || content.FindStackable(id) is not { } definition)
            throw new InvalidDataException("Invalid compound material selection");
        var rule = PvfStackableInventoryRules.Read(definition);
        if (rule.Type is not ("[material]" or "[material expert job]")) throw new InvalidDataException("Invalid compound material type");
        var bag = new List<EquipmentMaterialConsumption>();
        var saved = new List<EquipmentMaterialConsumption>();
        var now = DateTimeOffset.UtcNow;
        void Take(InventoryItemRecord item, List<EquipmentMaterialConsumption> target)
        {
            if (item.Item != id || item.State.Length != 212 || item.State[10] != 0 ||
                item.Sockets.Length != 0 || item.Auxiliary.Length != 0 || item.Fusion is { Length: > 0 } ||
                BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != id ||
                Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, now, neverExpire)) return;
            uint take = Math.Min(count, BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)));
            if (take == 0) return;
            target.Add(new(item, take));
            count -= take;
        }
        foreach (var item in state.Items.Where(i => i.Address.Space == 0 && i.Address.Slot >= 2)
            .OrderBy(i => i.Address.Slot != selectedSlot).ThenBy(i => i.Address.Slot))
        {
            Take(item, bag);
            if (count == 0) break;
        }
        if (count > 0 && storage?.Read(state.Account, state.Character) is { } vault)
        {
            foreach (var item in vault.Items.OrderBy(i => i.Address.Space).ThenBy(i => i.Address.Slot))
            {
                int capacity = item.Address.Space switch { 2 => vault.FirstCapacity, 12 => vault.AccountCapacity, 49 => vault.SecondCapacity, _ => 0 };
                if (item.Address.Slot >= 0 && item.Address.Slot < capacity) Take(item, saved);
                if (count == 0) break;
            }
        }
        if (count > 0) throw new InvalidDataException("Insufficient compound material in bags and vaults");
        return (bag.ToArray(), saved.ToArray());
    }

    // The allocator carries the preceding floor's high-water mark across moves/reconnect.
    // Only a reservation for this attempt belongs to the currently restored map.
    internal static bool ActorRange(long reservation, long attempt, long character, int first, int next, int records)
    {
        if (reservation == 0) return first == 0 && next == 0;
        return reservation > 0 && reservation <= attempt && first > character &&
            next >= first && next <= 65536 && (reservation != attempt || next - first == records);
    }
}
