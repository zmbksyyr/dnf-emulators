using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110BakalCraftCatalog
{
    public const string Path = "etc/customability/bakalsraid/bakalsraidweapon.cos";
    public IReadOnlyDictionary<uint, int> Groups { get; }
    public IReadOnlyDictionary<ushort, uint> Outputs { get; }
    public IReadOnlyDictionary<uint, long> Costs { get; }
    public Cn110MaterialAlternatives MaterialAlternatives { get; }
    readonly Dictionary<uint, byte[]> fixedOptions = new();

    public Cn110BakalCraftCatalog(PvfDocuments documents, PvfContentStore content)
    {
        MaterialAlternatives = new(documents);
        var table = PvfSpecialFields.Blocks(documents.Source.Read(Path), "epic item converter table").Single();
        int[][] Rows(string name)
        {
            var values = PvfSpecialFields.Integers(table, name);
            if (values.Length == 0 || values.Length % 2 != 0) throw new InvalidDataException("Invalid Bakal craft table: " + name);
            return values.Chunk(2).ToArray();
        }
        var slots = Rows("slot list"); var outputs = Rows("output"); var costs = Rows("material");
        if (slots.Any(r => r[0] is < 0 or > 2 || r[1] <= 0) || slots.Select(r => r[0]).Distinct().Count() != 3 ||
            outputs.Any(r => r[0] is < 1 or > 65535 || r[1] <= 0) || costs.Any(r => r[0] <= 0 || r[1] <= 0))
            throw new InvalidDataException("Invalid Bakal craft groups or costs");
        Groups = slots.ToDictionary(r => (uint)r[1], r => r[0]);
        Outputs = outputs.ToDictionary(r => (ushort)r[0], r => (uint)r[1]);
        Costs = costs.ToDictionary(r => (uint)r[0], r => (long)r[1]);
        foreach (uint item in Outputs.Values.Distinct())
        {
            var definition = content.FindEquipment(item) ?? throw new InvalidDataException("Missing Bakal output definition");
            var type = PvfUpgradeTicket.Values(definition, "[custom ability type]");
            var count = PvfUpgradeTicket.Values(definition, "[custom ability count]");
            if (type.Length != 1 || type[0].ValueKind != JsonValueKind.String || type[0].GetString() != "bakal weapon" ||
                count.Length != 1 || !count[0].TryGetInt32(out int n) || n is < 2 or > 3)
                throw new InvalidDataException("Unexpected Bakal output ability type");
            if (!definition.Sections.TryGetProperty("[fix custom ability]", out var rows) || rows.GetArrayLength() != 2)
                throw new InvalidDataException("Missing Bakal fixed options");
            var options = new byte[2]; var seen = new HashSet<int>();
            foreach (var row in rows.EnumerateArray())
            {
                if (row.GetArrayLength() != 2 || !row[0].TryGetInt32(out int index) || index is < 0 or > 1 ||
                    !row[1].TryGetInt32(out int option) || option is < 1 or > 255 || !seen.Add(index))
                    throw new InvalidDataException("Invalid Bakal fixed option");
                options[index] = (byte)option;
            }
            fixedOptions.Add(item, options);
        }
    }

    // Native 126ba20: fresh delivery state, five option bytes cleared, two authored options applied.
    public byte[] Initialize(uint item, byte[] state)
    {
        if (state.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(2)) != item ||
            !fixedOptions.TryGetValue(item, out var options)) throw new InvalidDataException("Invalid Bakal crafted item");
        byte[] result = state.ToArray(); result.AsSpan(114, 5).Clear(); options.CopyTo(result, 114); return result;
    }
}

public sealed class Cn110BakalCraft(SqliteInventoryStore store, Cn115Inventory inventory,
    Cn115ShopInventory delivery, Cn110BakalCraftCatalog catalog, Cn115BootstrapOptions options, Cn115Storage? storage)
{
    public sealed record Request(short[] Slots, ushort[] Opaque, ushort Output);
    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 16 || body[0] != 0) throw new InvalidDataException("Invalid Bakal craft extent or mode");
        short[] slots = new short[3]; ushort[] opaque = new ushort[3];
        for (int i = 0; i < 3; i++)
        {
            slots[i] = BinaryPrimitives.ReadInt16LittleEndian(body[(1 + i * 2)..]);
            opaque[i] = BinaryPrimitives.ReadUInt16LittleEndian(body[(7 + i * 2)..]);
        }
        if (slots.Any(s => s < 0) || slots.Distinct().Count() != 3) throw new InvalidDataException("Duplicate or invalid Bakal sources");
        return new(slots, opaque, BinaryPrimitives.ReadUInt16LittleEndian(body[13..]));
    }

    public InventoryUseResult Use(CharacterRecord character, string key, byte[] body)
    {
        var request = Parse(body);
        if (store.FindUse(character.AccountId, character.Id, key, body) is { } replay) return replay;
        if (!catalog.Outputs.TryGetValue(request.Output, out uint output)) throw new InvalidDataException("Unknown Bakal output selection");
        var owned = inventory.Items(character); var sources = new List<InventoryItemRecord>();
        for (int group = 0; group < 3; group++)
        {
            var item = owned.SingleOrDefault(i => i.Address == new ItemAddress(0, request.Slots[group]));
            if (item == null || !catalog.Groups.TryGetValue(item.Item, out int authored) || authored != group ||
                item.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item ||
                item.Fusion is { Length: > 0 } || item.State[13] != 0 || EquipmentEnhancementCn115.Read(item.State).AmplifyType > 4 ||
                Cn115ItemExpiration.IsExpired(item.State, null, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire) ||
                !inventory.CanPlace(character, item, item.Address))
                throw new InvalidDataException("Three eligible dragon weapons, one from each authored group, are required");
            inventory.TrainingRestrictions?.RequireAllowed(item, "restrict upgrade");
            sources.Add(item);
        }
        var payment = new Cn110ArmoryCosts(store, delivery, options, storage, catalog.MaterialAlternatives).Quote(character, owned, catalog.Costs);
        if (payment.Bag.Materials.Concat(payment.Vault).Any(m => sources.Any(i => i.Instance == m.Item.Instance)))
            throw new InvalidDataException("Bakal weapons overlap consumed materials");
        var remaining = Cn110ArmoryCosts.AfterPayment(owned.Where(i => sources.All(s => s.Instance != i.Instance)), payment.Bag.Materials);
        var plan = delivery.Plan(remaining, [(output, 1u)], initializeState: catalog.Initialize)
            ?? throw new InvalidDataException("Bakal output bag is full");
        if (plan.Updates.Length != 0 || plan.NewItems.Length != 1) throw new InvalidDataException("Unexpected Bakal output plan");
        byte[] response = new byte[16]; response[0] = 1;
        BinaryPrimitives.WriteInt16LittleEndian(response.AsSpan(1), plan.NewItems[0].Address.Slot);
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(3), output);
        return store.EnhanceOnce(character.AccountId, character.Id, key, body, null, null, payment.Bag.Materials,
            payment.Bag.Gold, payment.Bag.GoldCost, payment.Bag.Shared, response, deliveries: plan.NewItems,
            replacements: sources.Select(i => new EquipmentReplacement(i, null)).ToArray(), accountGold: payment.Bag.AccountGold,
            vaultMaterials: payment.Vault, vaultInitialCapacity: options.SelectionStorageCapacity)
            ?? throw new InvalidDataException("Bakal equipment or payment changed before commit");
    }
}
