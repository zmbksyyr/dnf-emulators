using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Storage
{
    private static bool AllowsAccountStorage(PvfContentRecord record, bool equipment, byte[]? state = null)
    {
        // Native 10cd740 and 10cdfc0. Only a positive count followed by an account
        // ownership token permits the trade-limited branch. No trade is spent by a vault move.
        bool hasLimit = record.Sections.TryGetProperty("[trade limit]", out var limits);
        bool accountLimit = hasLimit && limits.ValueKind == JsonValueKind.Array && limits.GetArrayLength() == 1 &&
            limits[0].ValueKind == JsonValueKind.Array && limits[0].GetArrayLength() == 2 &&
            limits[0][0].ValueKind == JsonValueKind.Number && limits[0][0].TryGetInt32(out int limit) && limit > 0 &&
            limits[0][1].ValueKind == JsonValueKind.String &&
            limits[0][1].GetString() is "[account]" or "[account equipped not trade]";
        if (!record.Sections.TryGetProperty("[attach type]", out var rows)) return accountLimit || (!equipment && !hasLimit);
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 ||
            rows[0].ValueKind != JsonValueKind.Array || rows[0].GetArrayLength() != 1 ||
            rows[0][0].ValueKind != JsonValueKind.String) return false;
        var kind = rows[0][0].GetString();
        return kind is "[account]" or "[free]" || (equipment && kind == "[account equipped not trade]") ||
               (kind == "[trade]" && accountLimit) ||
               (equipment && record.Id is 100354181 or 100391142 && kind == "[sealing]" && state is { Length: 212 } && state[13] == 1);
    }

    private void SelectBeadSlot(CharacterRecord character, StorageSnapshot snapshot, InventoryItemRecord? source, uint count,
        ref ItemAddress destination, ref InventoryItemRecord? occupant)
    {
        if (source?.Address.Space != 0 || count == 0 || !IsStorage(destination.Space) || occupant == null || source.Item != occupant.Item ||
            source.State.Length != 212 || occupant.State.Length != 212 || source.State[18] == occupant.State[18]) return;
        var definition = delivery.Stackable(source.Item);
        if (definition == null || PvfStackableInventoryRules.Read(definition).Type is not ("[enchant waste]" or "[material expert job]")) return;
        var normalized = occupant.State.ToArray();
        normalized[18] = source.State[18];
        if (!Cn110StackCompatibility.Items(source, occupant with { State = normalized })) return;
        if (!CanPlace(character, snapshot, source, destination) || !CanPlace(character, snapshot, occupant, destination))
            throw new InvalidDataException("Item cannot be stored at destination");
        byte space = destination.Space;
        int capacity = Capacity(snapshot, space);
        if (destination.Slot < 0 || destination.Slot >= capacity) throw new InvalidDataException("Invalid storage slot");
        var slots = snapshot.Items.Where(i => i.Address.Space == space && i.Address.Slot >= 0 && i.Address.Slot < capacity)
            .ToDictionary(i => i.Address.Slot);
        var limit = PvfStackableInventoryRules.Read(definition).StackLimit ?? options.ShopDefaultStackLimit;
        if (count > 0)
        {
            foreach (var entry in slots.OrderBy(p => p.Key))
            {
                var candidate = entry.Value;
                if (candidate.Instance == source.Instance || !Cn110StackCompatibility.Items(source, candidate)) continue;
                uint current = BinaryPrimitives.ReadUInt32LittleEndian(candidate.State.AsSpan(6));
                if (current > limit || count > limit - current) continue;
                destination = candidate.Address;
                occupant = candidate;
                return;
            }
        }
        for (int i = 0; i < capacity && i <= short.MaxValue; i++)
        {
            if (slots.ContainsKey((short)i)) continue;
            destination = new ItemAddress(space, (short)i);
            occupant = null;
            return;
        }
        throw new InvalidDataException("No warehouse slot for a bead with a different level");
    }
}

public sealed class Cn110EquipmentBulkPayments(SqliteInventoryStore store, Cn115ShopInventory delivery,
    Cn115BootstrapOptions options, Cn115Storage? storage, Lazy<Cn110MaterialAlternatives>? alternatives)
{
    public ushort Capacity => options.SelectionStorageCapacity;
    public Cn115Storage? MaterialStorage => options.ArmoryUseVaultMaterials ? storage : null;

    public Cn110EquipmentVault? CharacterVault { get; init; }

    public Cn115Storage? SelectedStorage(CharacterRecord character) =>
        (CharacterVault?.Enabled(character) == true && (options.PermitSelectedVaultMaterials || options.ArmoryUseAccountVaultGold))
        || (CharacterVault == null && options.ArmoryUseVaultMaterials)
            ? storage : null;

    public Cn110ArmoryCosts.Payment QuoteSelected(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items,
        IReadOnlyDictionary<uint, long> costs, bool useAlternatives = false)
    {
        var selected = SelectedStorage(character);
        bool characterEnabled = CharacterVault?.Enabled(character) == true;
        bool allowGold = selected != null && characterEnabled && options.ArmoryUseAccountVaultGold;
        var materialStorage = (options.PermitSelectedVaultMaterials || options.ArmoryUseVaultMaterials) ? selected : null;
        if (useAlternatives && alternatives?.Value is {} groups)
            return groups.Quote(store, delivery, options, materialStorage, character, items, costs, allowAccountGold: allowGold);
        if (materialStorage == null)
            return new(new Cn115EquipmentCosts(store, delivery, options).Quote(character, items, costs, allowGold), []);
        return new Cn110ArmoryCosts(store, delivery, options, materialStorage).Quote(character, items, costs, allowAccountGold: allowGold);
    }

    public InventoryUseResult ResetAwakening(CharacterRecord character, string key, byte[] identity,
        EquipmentAwakeningCn115.Request request, InventoryItemRecord item, IReadOnlyList<InventoryItemRecord> owned,
        PvfEquipment115? catalog = null)
    {
        if (request.MaterialGroup != -1 || request.ResultItem != uint.MaxValue)
            throw new InvalidDataException("Invalid awakening reset preview");
        byte current = EquipmentAwakeningCn115.Level(item.State);
        if (current == 0) throw new InvalidDataException("Equipment has no awakening level to reset");
        // Refund is a level-wide cumulative table, independent of the selected forward-payment group.
        var effectiveCatalog = catalog ?? PvfEquipment115.Default;
        var refund = (effectiveCatalog.Quote(item.Item, current, 1)
            ?? effectiveCatalog.Quote(item.Item, current, 0)
            ?? effectiveCatalog.Quote(item.Item, current, 2))?.Refund
            ?? throw new InvalidDataException("Equipment has no current awakening refund rule");
        if (refund.Any(r => r.Item == 0 && r.Count != 0))
            throw new InvalidDataException("Unsupported awakening gold refund rule");
        var rewards = refund.Where(r => r.Count > 0).GroupBy(r => r.Item)
            .Select(g => (g.Key, checked((uint)g.Sum(r => (long)r.Count)))).ToArray();
        var plan = delivery.Plan(owned, rewards) ?? throw new InvalidDataException("Awakening refund does not fit inventory");
        return store.EnhanceOnce(character.AccountId, character.Id, key, identity, item,
            EquipmentAwakeningCn115.Apply(item.State, 0, item.Item, false), [], checked((uint)store.Gold(character.AccountId, character.Id)),
            0, [], EquipmentAwakeningCn115.Success(), deliveries: plan.NewItems,
            replacements: plan.Updates.Select(u => new EquipmentReplacement(u.Before, u.After)).ToArray())
            ?? throw new InvalidDataException("Awakening equipment or refund inventory changed before commit");
    }

    public Cn110ArmoryCosts.Payment Quote(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items,
        IReadOnlyDictionary<uint, long> costs, bool useAlternatives = false)
    {
        var planner = new Cn110ArmoryCosts(store, delivery, options, MaterialStorage,
            useAlternatives ? alternatives?.Value : null);
        return planner.Quote(character, items, costs);
    }
}
public static class Cn110WeeklyEquipmentExpiry
{
    private static int? DeletionDay(PvfContentRecord item)
    {
        if (!item.Sections.TryGetProperty("[weekly delete item]", out var rows)) return null;
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != 1 ||
            rows[0].ValueKind != JsonValueKind.Array || rows[0].GetArrayLength() != 1 ||
            rows[0][0].ValueKind != JsonValueKind.Number || !rows[0][0].TryGetInt32(out int day) || day is < 0 or > 6)
            throw new InvalidDataException("Invalid CN weekly deletion day");
        return day;
    }

    public static bool Supports(PvfContentRecord item, string tag) =>
        tag is "[weekly delete item]" or "[able expire by em]" && DeletionDay(item).HasValue;

    public static DateTime? Deadline(PvfContentRecord item, DateTime? other, DateTimeOffset now)
    {
        if (DeletionDay(item) is not int day) return other;
        var local = now.ToOffset(TimeSpan.FromHours(8)).DateTime;
        var next = local.Date.AddHours(6).AddDays((day - (int)local.DayOfWeek + 7) % 7);
        if (next <= local) next = next.AddDays(7);
        return other.HasValue && other.Value < next ? other.Value : next;
    }
}
