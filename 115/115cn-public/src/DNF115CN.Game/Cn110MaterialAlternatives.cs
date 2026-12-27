using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Native 136cf20 / 136d260: ordered, directed groups; no transitive or reverse expansion.
public sealed class Cn110MaterialAlternatives
{
    readonly Dictionary<uint, uint[]> groups = new();
    public Cn110MaterialAlternatives(PvfDocuments documents)
    {
        var block = PvfSpecialFields.Blocks(documents.Source.Read("etc/detectionstone.etc"), "trans material list").Single();
        uint pending = 0;
        foreach (var section in PvfTokens.Sections(block, quotedLabels: false))
        {
            if (section.Name is not ("default index" or "list")) continue;
            if (section.Values.Any(t => !t.IsInteger || t.Bits <= 0))
                throw new InvalidDataException("Invalid material conversion member");
            var values = section.Integers.Select(v => checked((uint)v)).ToArray();
            if (section.Name == "default index")
            {
                if (pending != 0 || values.Length != 1) throw new InvalidDataException("Invalid material conversion key");
                pending = values[0];
            }
            else
            {
                if (pending == 0 || !groups.TryAdd(pending, values.Append(pending).Distinct().ToArray()))
                    throw new InvalidDataException("Orphan or duplicate material conversion list");
                pending = 0;
            }
        }
        if (pending != 0) throw new InvalidDataException("Missing material conversion members");
    }

    public IReadOnlyList<uint> Find(uint item) => groups.TryGetValue(item, out var group) ? group : new[] { item };

    public Cn110ArmoryCosts.Payment Quote(SqliteInventoryStore store, Cn115ShopInventory delivery,
        Cn115BootstrapOptions options, Cn115Storage? storage, CharacterRecord character,
        IReadOnlyList<InventoryItemRecord> items, IReadOnlyDictionary<uint, long> costs, bool allowAccountGold = true)
    {
        // Credits and ledger materials remain in the existing planner. Physical spends are never replanned.
        var ledger = costs.Where(c => c.Key == 0 || c.Value <= 0 || SqliteAccountMaterialStore.Contains(c.Key))
            .ToDictionary(c => c.Key, c => c.Value);
        var money = new Cn115EquipmentCosts(store, delivery, options).Quote(character, items, ledger, allowAccountGold && options.ArmoryUseAccountVaultGold);
        var vault = storage?.Read(character.AccountId, character.Id);
        // Account-vault rows and character inventory rows have independent primary keys.
        static (byte Table, long Instance) Identity(InventoryItemRecord item) =>
            ((byte)(item.Address.Space is 12 or 44 or 45 ? item.Address.Space : 0), item.Instance);
        var candidates = items.Where(i => !IsVault(i)).Concat(delivery.UsesAccountCommonItems ? store.AccountCommonItems(character.AccountId) : [])
            .Concat(vault?.Items ?? []).DistinctBy(Identity).ToArray();
        var rules = new Dictionary<uint, PvfStackableInventoryRules.Rule>();
        var spent = new Dictionary<(byte, long), EquipmentMaterialConsumption>();
        var now = DateTimeOffset.UtcNow;
        static bool IsVault(InventoryItemRecord item) => item.Address.Space is 2 or 12 or 49;
        int Capacity(InventoryItemRecord item) => item.Address.Space switch
        {
            2 => vault?.FirstCapacity ?? 0, 12 => vault?.AccountCapacity ?? 0, 49 => vault?.SecondCapacity ?? 0, _ => 0
        };
        long Reserve(IReadOnlyList<uint> alternatives, long needed)
        {
            var priority = alternatives.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
            foreach (uint id in alternatives)
            {
                if (!rules.ContainsKey(id)) rules.Add(id, PvfStackableInventoryRules.Read(delivery.Stackable(id)
                    ?? throw new InvalidDataException("Missing alternative material definition")));
            }
            foreach (var item in candidates.Where(i => priority.ContainsKey(i.Item))
                .OrderBy(IsVault).ThenBy(i => priority[i.Item])
                .ThenBy(i => i.Address.Space switch { 2 => 1, 49 => 2, 12 => 3, _ => 0 }).ThenBy(i => i.Address.Slot))
            {
                var rule = rules[item.Item];
                if (item.State.Length != 212 || item.Sockets.Length != 0 || item.Auxiliary.Length != 0 ||
                    item.Fusion is { Length: > 0 } || item.AvatarSuffix != 0 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item ||
                    Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, now, options.LocalPermanentItems)) continue;
                if (IsVault(item))
                {
                    if (item.Address.Slot < 0 || item.Address.Slot >= Capacity(item)) continue;
                }
                else if (!Cn115MaterialInventory.CanConsume(item, rule)) continue;
                uint available = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
                uint reserved = spent.TryGetValue(Identity(item), out var previous) ? previous.Count : 0;
                uint take = checked((uint)Math.Min(needed, checked(available - reserved)));
                if (take == 0) continue;
                spent[Identity(item)] = new(item, checked(reserved + take));
                needed -= take;
                if (needed == 0) break;
            }
            return needed;
        }
        var physical = costs.Where(c => c.Key != 0 && c.Value > 0 && !SqliteAccountMaterialStore.Contains(c.Key)).ToArray();
        // Native c3e400: reserve every canonical requirement before spending any substitute.
        var missing = physical.Select(c => (c.Key, Remaining: Reserve(new[] { c.Key }, checked((uint)c.Value)))).ToArray();
        foreach (var cost in missing)
            if (cost.Remaining > 0 && Reserve(Find(cost.Key), cost.Remaining) != 0)
                throw new InvalidDataException("Insufficient equipment material including alternatives");
        var plan = new Cn115EquipmentCosts.Plan(money.Gold, money.GoldCost,
            spent.Values.Where(m => !IsVault(m.Item)).ToArray(), money.Shared, money.Credits) { AccountGold = money.AccountGold };
        return new(plan, spent.Values.Where(m => IsVault(m.Item)).ToArray());
    }
}
