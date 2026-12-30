using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ArmoryCosts(SqliteInventoryStore store, Cn115ShopInventory delivery,
    Cn115BootstrapOptions options, Cn115Storage? storage, Cn110MaterialAlternatives? alternatives = null)
{
    public sealed record Payment(Cn115EquipmentCosts.Plan Bag, EquipmentMaterialConsumption[] Vault);

    // Use ordinary/shared materials first, then owned vault slots. Gold keeps the existing explicit option.
    public Payment Quote(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, IReadOnlyDictionary<uint, long> costs, bool allowAccountGold = true, bool preferAccountVaultGold = false)
    {
        if (alternatives != null) return alternatives.Quote(store, delivery, options, storage, character, items, costs, allowAccountGold);
        var vault = storage?.Read(character.AccountId, character.Id);
        var remaining = costs.ToDictionary(c => c.Key, c => c.Value);
        var consumed = new List<EquipmentMaterialConsumption>();
        var bagItems = items.Concat(delivery.UsesAccountCommonItems ? store.AccountCommonItems(character.AccountId) : [])
            .DistinctBy(i => ((byte)(SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space) ? i.Address.Space : 0), i.Instance)).ToArray();
        foreach (var cost in costs.Where(c => c.Key != 0 && c.Value > 0 && !SqliteAccountMaterialStore.Contains(c.Key)))
        {
            var definition = delivery.Stackable(cost.Key) ?? throw new InvalidDataException("Missing extraction material definition");
            var rule = PvfStackableInventoryRules.Read(definition);
            bool Valid(InventoryItemRecord i) => i.Item == cost.Key && i.State.Length == 212 && i.Sockets.Length == 0 &&
                i.Auxiliary.Length == 0 && i.Fusion is not { Length: > 0 } && BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(2)) == i.Item &&
                !Cn115ItemExpiration.IsExpired(i.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, options.LocalPermanentItems);
            long bag = bagItems.Where(i => Cn115MaterialInventory.CanConsume(i, rule) && Valid(i))
                .Sum(i => (long)BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)));
            long missing = Math.Max(0, cost.Value - bag);
            if (missing == 0 || vault == null) continue;
            foreach (var item in vault.Items.Where(Valid).OrderBy(i => i.Address.Space switch { 2 => 1, 49 => 2, 12 => 3, _ => 4 }).ThenBy(i => i.Address.Slot))
            {
                int capacity = item.Address.Space switch { 2 => vault.FirstCapacity, 12 => vault.AccountCapacity, 49 => vault.SecondCapacity, _ => 0 };
                if (item.Address.Slot < 0 || item.Address.Slot >= capacity) continue;
                uint take = checked((uint)Math.Min(missing, BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6))));
                if (take == 0) continue;
                consumed.Add(new(item, take)); remaining[cost.Key] -= take; missing -= take;
                if (missing == 0) break;
            }
        }
        return new(new Cn115EquipmentCosts(store, delivery, options).Quote(character, items, remaining, allowAccountGold && options.ArmoryUseAccountVaultGold, allowAccountGold && options.ArmoryUseAccountVaultGold && preferAccountVaultGold), consumed.ToArray());
    }

    public static InventoryItemRecord[] AfterPayment(IEnumerable<InventoryItemRecord> owned, IEnumerable<EquipmentMaterialConsumption> payment)
    {
        static (byte Table, long Instance) RowKey(InventoryItemRecord i) =>
            ((byte)(SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space) ? i.Address.Space : 0), i.Instance);
        var spends = payment.ToDictionary(m => RowKey(m.Item));
        return owned.Select(item =>
        {
            if (!spends.TryGetValue(RowKey(item), out var m)) return item;
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
            if (m.Count == count) return null;
            byte[] state = item.State.ToArray(); BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(6), checked(count - m.Count));
            return item with { State = state };
        }).Where(i => i != null).Cast<InventoryItemRecord>().ToArray();
    }
}
