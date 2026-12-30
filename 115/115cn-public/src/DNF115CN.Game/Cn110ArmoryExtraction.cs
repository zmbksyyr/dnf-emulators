using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110ExtractionCatalog
{
    public sealed record Recipe(uint[] Sources, int[] Groups, uint[] MultiItems, uint Gold,
        Dictionary<uint, uint> Materials, Dictionary<uint, uint> Substitutes, Dictionary<uint, uint> Rewards);
    public Recipe[] Recipes { get; }
    public int Maximum { get; }
    readonly PvfBoostUpTrainingEquipmentGroups? groups;

    public Cn110ExtractionCatalog(JsonElement rules, bool limited, PvfBoostUpTrainingEquipmentGroups? groups = null)
    {
        this.groups = groups;
        string section = limited ? "delezie weapon material" : "void soul";
        var root = rules.GetProperty("journal").EnumerateArray().Single(n => n.GetProperty("name").GetString() == section);
        var nodes = root.GetProperty("children").EnumerateArray().ToArray();
        Maximum = limited ? nodes.Single(n => n.GetProperty("name").GetString() == "max extraction count").GetProperty("values")[0].GetInt32() : int.MaxValue;
        if (Maximum <= 0) throw new InvalidDataException("Invalid extraction lifetime maximum");
        Recipes = nodes.Where(n => n.GetProperty("name").GetString() != "max extraction count").Select(n =>
        {
            var fields = Children(n); var costs = Children(fields["costs"]); var gold = costs["gold"];
            uint[] sources = Values(fields, "ability index");
            int[] indices = Values(fields, "ability groups").Select(v => checked((int)v)).ToArray();
            uint[] multi = Values(fields, "multiitem list");
            if ((sources.Length == 0) == (indices.Length == 0) || sources.Length != 0 && multi.Length != 0)
                throw new InvalidDataException("Invalid extraction source groups");
            uint goldCost = gold.GetProperty("values").EnumerateArray().Single().GetUInt32();
            if (goldCost == 0) throw new InvalidDataException("Invalid extraction gold cost");
            var recipe = new Recipe(sources, indices, multi, goldCost, Pairs(costs["materials"]),
                Pairs(Children(gold)["substitute materials"]), Pairs(fields["rewards"]));
            if (recipe.Rewards.Count == 0 || recipe.Rewards.Keys.Intersect(sources.Concat(recipe.Materials.Keys).Concat(recipe.Substitutes.Keys)).Any())
                throw new InvalidDataException("Extraction reward overlaps consumed material");
            return recipe;
        }).ToArray();
    }

    public Recipe Find(uint source)
    {
        var matches = Recipes.Where(r => r.Sources.Contains(source) || r.MultiItems.Contains(source) ||
            r.Groups.Length > 0 && (groups?.Contains(r.Groups, source) ?? false)).ToArray();
        return matches.Length == 1 ? matches[0] : throw new InvalidDataException("No unique PVF extraction recipe for source");
    }

    static Dictionary<string, JsonElement> Children(JsonElement node) => node.GetProperty("children").EnumerateArray().ToDictionary(n => n.GetProperty("name").GetString()!);
    static uint[] Values(Dictionary<string, JsonElement> fields, string key) => fields.TryGetValue(key, out var node)
        ? node.GetProperty("values").EnumerateArray().Select(v => v.GetUInt32()).ToArray() : [];
    static Dictionary<uint, uint> Pairs(JsonElement node)
    {
        uint[] values = node.GetProperty("values").EnumerateArray().Select(v => v.GetUInt32()).ToArray();
        if (values.Length % 2 != 0 || values.Any(v => v == 0)) throw new InvalidDataException("Invalid extraction material pairs");
        return Enumerable.Range(0, values.Length / 2).ToDictionary(i => values[i * 2], i => values[i * 2 + 1]);
    }
}

public sealed class Cn110ArmoryExtraction(SqliteInventoryStore store, Cn110ArmoryTransactions counters,
    Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options,
    Cn110ExtractionCatalog catalog, bool limited, Cn115Storage? storage = null)
{
    public sealed record Request(uint Source, int Count, uint Currency);
    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 16) throw new InvalidDataException("Extraction expects a 16-byte body");
        int source = BinaryPrimitives.ReadInt32LittleEndian(body), count = BinaryPrimitives.ReadInt32LittleEndian(body[4..]), currency = BinaryPrimitives.ReadInt32LittleEndian(body[8..]);
        if (source <= 0 || count <= 0 || currency < 0) throw new InvalidDataException("Invalid extraction request");
        return new((uint)source, count, (uint)currency);
    }

    public static byte[] Result(bool success, ushort error = 1)
    {
        byte[] body = new byte[8]; body[0] = success ? (byte)1 : (byte)0;
        if (!success) BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error);
        return body;
    }

    public InventoryUseResult Extract(CharacterRecord character, string key, byte[] identity)
    {
        var request = Parse(identity);
        var replay = store.FindUse(character.AccountId, character.Id, key, identity);
        if (replay != null) return replay;
        if (Cn115HolyEquipmentCatalog.IsBaseItem(request.Source))
            throw new InvalidDataException("Permanent holy equipment cannot be consumed by extraction");
        var recipe = catalog.Find(request.Source);
        int used = limited ? counters.Used(character.AccountId, character.Id) : 0;
        if (used < 0 || (long)used + request.Count > catalog.Maximum) throw new InvalidDataException("Extraction lifetime limit reached");
        var costs = recipe.Materials.ToDictionary(c => c.Key, c => checked((long)c.Value * request.Count));
        void Cost(uint item, uint count) => costs[item] = checked(costs.GetValueOrDefault(item) + (long)count * request.Count);
        if (request.Currency == 0) Cost(0, recipe.Gold);
        else if (recipe.Substitutes.TryGetValue(request.Currency, out uint amount)) Cost(request.Currency, amount);
        else throw new InvalidDataException("Unknown extraction payment material");
        var armory = new List<ArmoryChange>();
        if (recipe.Sources.Contains(request.Source)) Cost(request.Source, 1);
        else
        {
            inventory.Armory.Initialize(character);
            uint quantity = store.Armory(character.AccountId, character.Id).SingleOrDefault(i => i.Item == request.Source)?.Quantity ?? 0;
            if (quantity < request.Count) throw new InvalidDataException("Insufficient registered extraction equipment");
            var equipment = inventory.Equipment(request.Source) ?? throw new InvalidDataException("Missing extraction equipment");
            uint maximum = Math.Max(quantity, inventory.Armory.Catalog.Maximum(equipment));
            armory.Add(new(request.Source, quantity, -request.Count, maximum, (uint)request.Count));
        }
        var owned = inventory.Items(character);
        var payment = new Cn110ArmoryCosts(store, delivery, options, storage).Quote(character, owned, costs);
        var paid = payment.Bag;
        var rewards = recipe.Rewards.Select(r => (r.Key, checked(r.Value * (uint)request.Count))).ToArray();
        var plan = delivery.Plan(Cn110ArmoryCosts.AfterPayment(owned, paid.Materials), rewards)
            ?? throw new InvalidDataException("Extraction rewards do not fit inventory");
        return store.EnhanceOnce(character.AccountId, character.Id, key, identity, null, null,
            paid.Materials, paid.Gold, paid.GoldCost, paid.Shared, Result(true), deliveries: plan.NewItems,
            replacements: plan.Updates.Select(u => new EquipmentReplacement(u.Before, u.After)).ToArray(), armory: armory,
            accountGold: paid.AccountGold, extractionQuota: limited ? new(used, request.Count, catalog.Maximum) : null,
            vaultMaterials: payment.Vault, vaultInitialCapacity: options.SelectionStorageCapacity) ?? throw new InvalidDataException("Extraction materials or quota changed before commit");
    }

    public Task SendUsageAsync(GameConnectionState c, CharacterRecord character, CancellationToken ct)
    {
        byte[] body = new byte[8]; BinaryPrimitives.WriteInt32LittleEndian(body, Math.Max(0, counters.Used(character.AccountId, character.Id)));
        return c.Sink.SendAsync(GamePacketCn115.Seal(0, 2757, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, 2757, body, true)), "CN110 lifetime extraction usage", ct);
    }
}

public sealed class Cn110ArmoryExtractionHandler(ushort opcode, ICharacterStore characters, Cn110ArmoryExtraction service,
    Cn115Inventory inventory, IProtocolLog log, Cn115Storage? storage = null) : IGameMessageHandler
{
    readonly string epoch = Guid.NewGuid().ToString("N");
    public byte Category => 1;
    public ushort OpCode => opcode;
    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = c.Session.ReadIdentity();
        if (c.Session.State != SessionState.CharacterSelected || frame.Length != 29 || c.Cn115KeyMaterial is not { Length: 334 } ||
            stamp.Account is not long account || stamp.Character is not long id || characters.Find(account, id) is not { } character) return;
        byte[] response;
        try
        {
            byte[] body = Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, frame.Span[13..], false);
            ushort sequenceR322 = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            string key = Cn110ArmoryWireReplayR322.Extract(account, id, opcode, sequenceR322, body);
            response = service.Extract(character, key, body).Response;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "ARMORY-EXTRACT", "Not applied: " + ex.Message, c.ConnectionId);
            response = Cn110ArmoryExtraction.Result(false);
        }
        if (!c.Session.Owns(stamp)) return;
        await inventory.SendBagsAsync(c, character, ct);
        if (storage != null) await storage.SendAsync(c, character, ct);
        await inventory.Armory.SendAsync(c, character, ct);
        if (opcode == 2363) await service.SendUsageAsync(c, character, ct);
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, response, true)), "CN110 extraction result", ct);
    }
}
