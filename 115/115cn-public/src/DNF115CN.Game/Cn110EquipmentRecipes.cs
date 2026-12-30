using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110EquipmentRecipes(SqliteInventoryStore store, Cn115Inventory inventory,
    Cn115ShopInventory delivery, Cn115BootstrapOptions options, Cn115Storage? storage)
{
    public sealed record Recipe(uint Input, uint Output, bool KeepEmblems, Dictionary<uint, long> Costs);
    static JsonElement[] Values(PvfContentRecord item, string field) => PvfCompoundItemRules.Values(item, field);
    public static bool Supports(PvfContentRecord source)
    {
        var rule = PvfStackableInventoryRules.Read(source);
        var kind = Values(source, "[string data]");
        if (rule.Type != "[recipe]" || !rule.TypeParameters.SequenceEqual(new[] { 1 }) ||
            kind.Length != 1 || kind[0].ValueKind != JsonValueKind.String || kind[0].GetString() != "[weaving]")
        {
            return false;
        }
        // Stackable-to-stackable conversions like 10404690 omit [maintain ability] and belong to PvfCompoundItemRules.
        return source.Sections.TryGetProperty("[maintain ability]", out _) || IsMineDrawing(source);
    }

    // These eight 115 drawings create ordinary equipment directly from materials.
    // Do not infer that other [weaving] drawings without inheritance are guaranteed.
    private static bool IsMineDrawing(PvfContentRecord source) =>
        source.Id is >= 10313442 and <= 10313449 && PvfCompoundItemRules.SimpleWeaving(source);

    // 115 inheritance drawings (10304545..10304569) use numeric subtypes.
    // Compare values without converting numbers into strings or accepting mixed representations.
    private static bool SameSubtype(PvfContentRecord source, PvfContentRecord result)
    {
        var left = Values(source, "[sub type]");
        var right = Values(result, "[sub type]");
        return left.Length == right.Length && left.Zip(right).All(pair =>
            (pair.First.ValueKind is JsonValueKind.String or JsonValueKind.Number) &&
            JsonElement.DeepEquals(pair.First, pair.Second));
    }

    // Native c480c0. Do not interpret unsupported probabilistic/profession recipes as guaranteed upgrades.
    public Recipe Read(PvfContentRecord blueprint)
    {
        var maintain = Values(blueprint, "[maintain ability]");
        bool mine = IsMineDrawing(blueprint);
        if (!Supports(blueprint) || !mine && (maintain.Length != 1 || maintain[0].ValueKind != JsonValueKind.String || maintain[0].GetString() != "normal"))
            throw new InvalidDataException("Unsupported equipment blueprint kind");
        if (blueprint.Sections.TryGetProperty("[success rate]", out _))
        {
            var rate = Values(blueprint, "[success rate]");
            if (rate.Length != 1 || !rate[0].TryGetInt32(out int pct) || pct != 10000)
                throw new InvalidDataException("Unsupported equipment recipe rule: [success rate]");
        }
        foreach (string field in new[] { "[need skill]", "[fail output]", "[creation rate]", "[int data]",
            "[expertjob only]", "[remodel random]", "[max random option enchant]", "[use 2nd upgrade table]", "[emancipate group]", "[cool time]" })
            if (blueprint.Sections.TryGetProperty(field, out _)) throw new InvalidDataException("Unsupported equipment recipe rule: " + field);
        var output = Values(blueprint, "[output item]");
        if (output.Length != 2 || !output[0].TryGetUInt32(out uint result) || result == 0 ||
            !output[1].TryGetUInt32(out uint count) || count != 1 || inventory.Rule(result) is not { } outputRule ||
            inventory.Shape(result) != TownEquipmentCn115.Shape.Ordinary)
            throw new InvalidDataException("Equipment blueprint requires one ordinary output");
        var input = Values(blueprint, "[input item]");
        if (input.Length == 0 || input.Length % 2 != 0) throw new InvalidDataException("Invalid blueprint inputs");
        uint equipment = 0; var costs = new Dictionary<uint, long>();
        void Cost(uint item, uint amount) => costs[item] = checked(costs.GetValueOrDefault(item) + amount);
        for (int i = 0; i < input.Length; i += 2)
        {
            if (!input[i].TryGetUInt32(out uint id) || !input[i + 1].TryGetUInt32(out uint amount) || amount == 0)
                throw new InvalidDataException("Invalid blueprint input pair");
            if (mine)
            {
                if (input.Length != 10 || costs.ContainsKey(id) || id <= 2 || inventory.Rule(id) != null ||
                    delivery.Stackable(id) is not { } material || PvfStackableInventoryRules.Read(material).Type != "[material]")
                    throw new InvalidDataException("Mine drawing requires five distinct stackable materials");
                Cost(id, amount);
            }
            else if (inventory.Rule(id) is { } rule)
            {
                if (equipment != 0 || amount != 1 || inventory.Shape(id) != TownEquipmentCn115.Shape.Ordinary || rule.Type != outputRule.Type ||
                    !SameSubtype(inventory.Equipment(id)!, inventory.Equipment(result)!))
                    throw new InvalidDataException("Ambiguous or incompatible equipment recipe input");
                equipment = id;
            }
            else
            {
                if (id != 0 && delivery.Stackable(id) == null) throw new InvalidDataException("Missing blueprint material definition");
                Cost(id, amount);
            }
        }
        var gold = Values(blueprint, "[need gold]");
        if (gold.Length != 0)
        {
            if (gold.Length != 1 || !gold[0].TryGetUInt32(out uint amount)) throw new InvalidDataException("Invalid blueprint gold");
            Cost(0, amount);
        }
        if (costs.ContainsKey(checked((uint)blueprint.Id))) throw new InvalidDataException("Blueprint cost overlaps itself");
        bool keep = blueprint.Sections.TryGetProperty("[maintain socket stat]", out _);
        if (keep && Values(blueprint, "[maintain socket stat]").Length != 0) throw new InvalidDataException("Invalid emblem preservation flag");
        return new(equipment, result, keep, costs);
    }

    public InventoryUseResult Use(CharacterRecord character, string key, byte[] body)
    {
        if (store.FindUse(character.AccountId, character.Id, key, body) is { } replay) return replay;
        var request = CompoundItemCn115.Parse(body);
        if (request.Count != 1) throw new InvalidDataException("Equipment blueprints process one item at a time");
        var owned = inventory.Items(character);
        var blueprint = owned.SingleOrDefault(i => i.Address == new ItemAddress(0, request.Slot))
            ?? throw new InvalidDataException("Equipment blueprint is no longer owned");
        var definition = delivery.Stackable(blueprint.Item) ?? throw new InvalidDataException("Missing blueprint definition");
        var recipe = Read(definition); var rule = PvfStackableInventoryRules.Read(definition);
        var level = Values(definition, "[minimum level]");
        var jobs = Values(definition, "[usable job]").Select(v => v.GetString()).ToArray();
        var places = Values(definition, "[action usable place]").Select(v => v.GetString()).ToArray();
        if (!ValidStack(blueprint) || !Cn115StackableSlots.CanPlace(rule, blueprint.Address.Slot, options) ||
            level.Length > 1 || level.Length == 1 && (!level[0].TryGetInt32(out int minimum) || character.Level < minimum) ||
            jobs.Length != 0 && !jobs.Contains("[all]") && !jobs.Contains(inventory.JobToken(character)) ||
            places.Length != 0 && !places.Contains("[village]") ||
            Cn115ItemExpiration.IsExpired(blueprint.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire))
            throw new InvalidDataException("Blueprint ownership, level, job, town or expiry condition failed");
        inventory.TrainingRestrictions?.RequireAllowed(blueprint, "restrict compound");
        InventoryItemRecord? source = null; byte[]? changed = null;
        if (recipe.Input != 0)
        {
            var now = store.Clock.GetUtcNow();
            source = owned.Where(i => i.Item == recipe.Input && i.Address.Space == 0 && i.Address.Slot >= 9)
                .OrderBy(i => i.Address.Slot).FirstOrDefault(i => Eligible(i, recipe.KeepEmblems) &&
                    inventory.TrainingRestrictions?.Restricts(i, "restrict upgrade") != true &&
                    inventory.CanPlace(character, i, i.Address) &&
                    !Cn115ItemExpiration.IsExpired(i.State, null, now, inventory.ItemsNeverExpire))
                ?? throw new InvalidDataException("Usable recipe equipment input is missing");
            changed = source.State.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(2), recipe.Output);
            if (inventory.Rule(recipe.Output)!.Durability is int durability)
                BinaryPrimitives.WriteUInt16LittleEndian(changed.AsSpan(11), checked((ushort)Math.Min(
                    BinaryPrimitives.ReadUInt16LittleEndian(changed.AsSpan(11)), durability)));
        }
        var payment = Cn110EquipmentVault.Quote(inventory, store, delivery, options, character, owned, recipe.Costs);
        if (payment.Bag.Materials.Any(m => m.Item.Instance == blueprint.Instance || m.Item.Instance == source?.Instance))
            throw new InvalidDataException("Recipe payment overlaps blueprint or equipment");
        var materials = payment.Bag.Materials.Append(new EquipmentMaterialConsumption(blueprint, 1)).ToArray();
        CashShopDelivery[] deliveries = []; byte[] wire;
        if (source != null)
        {
            wire = changed!.ToArray(); BinaryPrimitives.WriteInt16LittleEndian(wire, source.Address.Slot);
        }
        else
        {
            var plan = delivery.Plan(Cn110ArmoryCosts.AfterPayment(owned, materials), [(recipe.Output, 1u)])
                ?? throw new InvalidDataException("Equipment bag is full");
            if (plan.Updates.Length != 0 || plan.NewItems.Length != 1) throw new InvalidDataException("Unexpected equipment craft plan");
            deliveries = plan.NewItems; wire = deliveries[0].State.ToArray();
            BinaryPrimitives.WriteInt16LittleEndian(wire, deliveries[0].Address.Slot);
        }
        return store.EnhanceOnce(character.AccountId, character.Id, key, body, source, changed, materials,
            payment.Bag.Gold, payment.Bag.GoldCost, payment.Bag.Shared, CompoundItemCn115.Success([wire]),
            replacementItem: source == null ? null : recipe.Output, deliveries: deliveries,
            accountGold: payment.Bag.AccountGold, vaultMaterials: payment.Vault,
            vaultInitialCapacity: options.SelectionStorageCapacity) ?? throw new InvalidDataException("Recipe equipment or payment changed");
    }

    static bool Eligible(InventoryItemRecord item, bool keepEmblems) =>
        item.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == item.Item &&
        item.State[13] == 0 && item.State[109] == 0 && item.Sockets.Length == 0 && item.Auxiliary.Length == 0 && item.Fusion is not { Length: > 0 } &&
        EquipmentEnhancementCn115.Read(item.State).AmplifyType <= 4 && BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(124)) == 0 &&
        item.State[60] < 3 && (keepEmblems || item.State.AsSpan(60, 9).IndexOfAnyExcept((byte)0) < 0) &&
        item.State.AsSpan(154).IndexOfAnyExcept((byte)0) < 0;

    static bool ValidStack(InventoryItemRecord i) => i.State.Length == 212 && i.Sockets.Length == 0 && i.Auxiliary.Length == 0 &&
        i.Fusion is not { Length: > 0 } && i.AvatarSuffix == 0 && BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(2)) == i.Item &&
        BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)) > 0;

    public Task SendStorageAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct) =>
        storage?.SendAsync(c, character, ct) ?? Task.CompletedTask;
}
