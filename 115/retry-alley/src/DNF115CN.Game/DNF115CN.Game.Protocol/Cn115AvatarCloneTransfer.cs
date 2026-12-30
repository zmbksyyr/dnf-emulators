#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Security.Cryptography;
using DNF115CN.Pvf;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Inventory-only conversion of an owned clone. Weapon and skin have distinct PVF categories.</summary>
public sealed class Cn115AvatarCloneTransfer(SqliteInventoryStore store, Cn115Inventory inventory,
    PvfAvatarAbilityCatalog abilities, PvfDocuments documents)
{
    private sealed record Request(uint Mode, byte TicketSpace, ushort TicketSlot, uint Ticket,
        byte Option, uint Selection, byte SourceSpace, ushort SourceSlot, uint Source);

    private static Request Parse(ushort code, byte[] body)
    {
        if (code == 1979 && RawTransfer1979Cn115.TryRead(body, out var weapon) && weapon is not null)
            return new(weapon.Raw1, weapon.Raw5, weapon.Raw6, weapon.Raw8, weapon.Raw12,
                weapon.Raw13, weapon.Raw17, weapon.Raw18, weapon.Raw20);
        if (code == 2163 && SkinCloneTransferRequestCn115.TryRead(body, out var skin) && skin is not null)
            return new(skin.Raw1, skin.Raw5, skin.Raw6, skin.Raw8, skin.Raw12,
                skin.Raw13, skin.Raw17, skin.Raw18, skin.Raw20);
        throw new InvalidDataException("Invalid clone conversion request");
    }

    private static bool MatchesAction(PvfContentRecord ticket, string action, uint mode)
    {
        // 'avartar' is the literal spelling in the pinned action table.
        var fields = PvfUpgradeTicket.Values(ticket, "[action type]");
        return fields.Length == 2 && fields[0].ValueKind == JsonValueKind.String && fields[0].GetString() == action
            && fields[1].ValueKind == JsonValueKind.Number && fields[1].TryGetUInt32(out var variant) && variant == mode;
    }

    private bool EligibleStack(InventoryItemRecord item, DateTimeOffset now)
    {
        if (item.State.Length != 212 || item.Sockets.Length != 0
            || item.Auxiliary.Length != 0 || item.Fusion is { Length: > 0 }
            || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item
            || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) == 0) return false;
        var definition = inventory.Stackable(item.Item) ?? throw new InvalidDataException("Missing material PVF");
        var rule = PvfStackableInventoryRules.Read(definition);
        return Cn115MaterialInventory.CanConsume(item, rule)
            && !Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire);
    }

    private List<EquipmentMaterialConsumption> Cost(PvfContentRecord definition, InventoryItemRecord ticket,
        IEnumerable<InventoryItemRecord> items, DateTimeOffset now)
    {
        List<EquipmentMaterialConsumption> cost = [new(ticket, 1)];
        if (!definition.Sections.TryGetProperty("[need material]", out var rows)) return cost;
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() == 0)
            throw new InvalidDataException("Empty ticket material rule");
        var required = new Dictionary<uint, uint>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() == 0 || row.GetArrayLength() % 2 != 0)
                throw new InvalidDataException("Invalid ticket material rule");
            for (int i = 0; i < row.GetArrayLength(); i += 2)
            {
                if (row[i].ValueKind != JsonValueKind.Number || !row[i].TryGetUInt32(out var id) || id == 0 || id == ticket.Item
                    || row[i + 1].ValueKind != JsonValueKind.Number || !row[i + 1].TryGetUInt32(out var amount) || amount == 0)
                    throw new InvalidDataException("Invalid required material");
                required[id] = checked(required.GetValueOrDefault(id) + amount);
            }
        }
        foreach (var (id, amount) in required)
        {
            uint left = amount;
            foreach (var stack in items.Where(x => x.Item == id).OrderBy(x => x.Address.Slot))
            {
                if (!EligibleStack(stack, now)) continue;
                uint used = Math.Min(left, BinaryPrimitives.ReadUInt32LittleEndian(stack.State.AsSpan(6)));
                cost.Add(new(stack, used));
                left -= used;
                if (left == 0) break;
            }
            if (left != 0) throw new InvalidDataException("Insufficient clone conversion materials");
        }
        return cost;
    }

    private sealed record Candidate(uint Id, string Part, string[] Jobs, string Attach, int Filter, int Group);
    private static readonly int[] SkillLevels = [40, 45, 60, 70, 75, 80];
    private readonly Lazy<Candidate[]> candidates = new(() => LoadSeries(documents));

    // Use the PVF list, not item-ID arithmetic: level 45 is not always adjacent to 40.
    private static Candidate[] LoadSeries(PvfDocuments docs)
    {
        var result = new List<Candidate>();
        foreach (var (id, path) in docs.Index("equipment"))
        {
            if (id <= 0 || (!path.Contains("/avatar/skin/", StringComparison.OrdinalIgnoreCase)
                && !path.Contains("/avatar/weapon/", StringComparison.OrdinalIgnoreCase))) continue;
            var fields = PvfDocuments.Sections(docs.Tokens(docs.Resolve("equipment", path)));
            if (!fields.TryGetProperty("[skill levelup group]", out var skill)
                || !fields.TryGetProperty("[item category]", out var category)
                || !category.EnumerateArray().Any(row => row.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String && v.GetString() == "clear avatar"))
                || !fields.TryGetProperty("[grade]", out var grade) || grade[0][0].GetInt32() != 3) continue;
            int group = skill[0][0].GetInt32();
            if (!SkillLevels.Contains(group / 100)) continue;
            var part = fields.GetProperty("[equipment type]")[0][0].GetString();
            if (part is not ("[skin avatar]" or "[weapon avatar]")) continue;
            var jobs = fields.GetProperty("[usable job]")[0].EnumerateArray().Select(v => v.GetString()!).ToArray();
            result.Add(new Candidate((uint)id, part, jobs, fields.GetProperty("[attach type]")[0][0].GetString()!,
                fields.GetProperty("[avatar func filter]")[0][0].GetInt32(), group));
        }
        return result.ToArray();
    }

    private uint Destination(Request req, PvfContentRecord source, string job, string part, int level)
    {
        int grade = PvfAvatarRecastCatalog.Number(source, "[grade]");
        if (grade is not (2 or 3) || !inventory.IsClone(req.Source))
            throw new InvalidDataException("Expected a basic or rare clear clone");
        // [SERVER_POLICY] Solo play pins the job to the selected character (including
        // mode 0); modes 0/1 randomize level, mode 2 uses the zero-based level choice.
        // Do not convert a random-clear skin or switch to a less restrictive series.
        int filter = PvfAvatarRecastCatalog.Number(source, "[avatar func filter]");
        var attach = PvfUpgradeTicket.Values(source, "[attach type]").Single().GetString();
        var all = candidates.Value;
        var family = all.Where(x => x.Part == part && x.Filter == filter && x.Jobs.Contains(job)
            && (grade == 3 ? x.Attach == attach : x.Attach == (filter == 0 ? "[trade delete]" : "[trade]"))).ToArray();
        if (grade == 3 && !family.Any(x => x.Id == req.Source))
        {
            // All-job releases still have a specific skill-group suffix. Match the
            // character's job from the class-specific PVF series before admitting it.
            var suffixes = all.Where(x => x.Part == part && x.Jobs.Contains(job)).Select(x => x.Group % 100).ToHashSet();
            family = all.Where(x => x.Part == part && x.Filter == filter && x.Attach == attach
                && x.Jobs.Contains("[all]") && suffixes.Contains(x.Group % 100)).ToArray();
            if (!family.Any(x => x.Id == req.Source)) throw new InvalidDataException("Incompatible clone series");
        }
        int selection = req.Mode == 2 ? checked((int)req.Selection) : RandomNumberGenerator.GetInt32(SkillLevels.Length);
        if ((uint)selection >= SkillLevels.Length) throw new InvalidDataException("Unknown clone skill selection");
        var matches = family.Where(x => x.Group / 100 == SkillLevels[selection]).OrderBy(x => x.Id).ToArray();
        if (matches.Length == 0) throw new InvalidDataException("No compatible clone reward");
        int seriesIndex = 0;
        if (grade == 3)
        {
            var origin = family.Single(x => x.Id == req.Source);
            var peers = family.Where(x => x.Group == origin.Group).OrderBy(x => x.Id).ToArray();
            seriesIndex = Array.FindIndex(peers, x => x.Id == req.Source);
            if (peers.Length != matches.Length || seriesIndex < 0) throw new InvalidDataException("Ambiguous clone family");
        }
        var id = matches[seriesIndex].Id;
        var result = inventory.Equipment(id) ?? throw new InvalidDataException("Missing clone reward");
        var rule = inventory.Rule(id) ?? throw new InvalidDataException("Missing reward equipment rule");
        if (!PvfEquipmentRules.MeetsBaseRequirements(rule, level, job, part) || !inventory.IsClone(id)
            || inventory.Shape(id) != TownEquipmentCn115.Shape.Avatar || !PvfAvatarOptions.Allows(result, req.Option, abilities, job))
            throw new InvalidDataException("Invalid clone reward or option");
        return id;
    }

    public InventoryUseResult Execute(CharacterRecord role, string key, ushort code, byte[] body)
    {
        var req = Parse(code, body);
        if (!role.TutorialCompleted || req.Mode > 2 || req.TicketSpace != 0 || req.SourceSpace != 1
            || req.SourceSlot > short.MaxValue || req.TicketSlot > short.MaxValue || req.Option > 3
            || (req.Mode == 2 && req.Selection >= SkillLevels.Length))
            throw new InvalidDataException("Invalid clone conversion fields");
        // The sender leaves the prefix and the non-mode-2 selection unspecified.
        var identity = body.ToArray(); identity[0] = 0;
        if (req.Mode != 2) identity.AsSpan(13, 4).Clear();
        var prior = store.FindUse(role.AccountId, role.Id, key, identity);
        if (prior is not null) return prior;
        string job = inventory.JobToken(role) ?? throw new InvalidDataException("Unknown character job");
        string part = code == 1979 ? "[weapon avatar]" : "[skin avatar]";
        string action = code == 1979 ? "[transform weapon clone avartar]" : "[transform skin clone avartar]";
        var items = inventory.MaterialItems(role);
        var now = DateTimeOffset.UtcNow;
        var ticket = items.SingleOrDefault(x => x.Address == new ItemAddress(0, (short)req.TicketSlot) && x.Item == req.Ticket);
        var target = items.SingleOrDefault(x => x.Address == new ItemAddress(1, (short)req.SourceSlot) && x.Item == req.Source);
        if (ticket is null || !EligibleStack(ticket, now) || target is null || target.State.Length != 212
            || target.Fusion is { Length: > 0 } || target.Sockets.Length > 65536 || target.Auxiliary.Length > 65536
            || BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2)) != target.Item
            || Cn115ItemExpiration.IsExpired(target.State, null, now, inventory.ItemsNeverExpire))
            throw new InvalidDataException("Missing, expired or malformed clone or ticket");
        var ticketDef = inventory.Stackable(ticket.Item) ?? throw new InvalidDataException("Missing ticket PVF");
        var ticketRule = PvfConsumableRules.Read(ticketDef, inventory.ItemsNeverExpire);
        if (!MatchesAction(ticketDef, action, req.Mode) || ticketRule.MinimumLevel > role.Level
            || (ticketRule.Jobs.Length != 0 && !ticketRule.Jobs.Contains("[all]") && !ticketRule.Jobs.Contains(job)))
            throw new InvalidDataException("Incompatible clone ticket");
        var source = inventory.Equipment(target.Item) ?? throw new InvalidDataException("Missing source PVF");
        var rule = inventory.Rule(target.Item) ?? throw new InvalidDataException("Missing source rule");
        var levelRange = PvfUpgradeTicket.Values(ticketDef, "[check usable itemlevel]");
        if (inventory.Shape(target.Item) != TownEquipmentCn115.Shape.Avatar
            || !PvfEquipmentRules.MeetsBaseRequirements(rule, role.Level, job, part)
            || (levelRange.Length != 0 && (levelRange.Length != 2 || rule.MinimumLevel < levelRange[0].GetInt32()
                || rule.MinimumLevel > levelRange[1].GetInt32()))) throw new InvalidDataException("Incompatible clone source");
        var materials = Cost(ticketDef, ticket, items, now);
        uint id = Destination(req, source, job, part, role.Level);
        var next = target.State.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(2), id);
        BinaryPrimitives.WriteUInt16LittleEndian(next.AsSpan(11), req.Option);
        if (next.AsSpan().SequenceEqual(target.State)) throw new InvalidDataException("No change to clone");
        byte[] reply = [1, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1), req.SourceSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(3), id);
        return store.EnhanceOnce(role.AccountId, role.Id, key, identity, target, next, materials,
            checked((uint)store.Gold(role.AccountId, role.Id)), 0, Array.Empty<EquipmentSharedConsumption>(), reply, id)
            ?? throw new InvalidDataException("Clone or ticket changed before commit");
    }
}

public sealed class Cn115AvatarCloneTransferHandler(ushort code, ICharacterStore characters, Cn115Inventory inventory,
    Cn115AvatarCloneTransfer service, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode { get; } = code is 1979 or 2163 ? code : throw new ArgumentOutOfRangeException(nameof(code));
    private readonly string instance = Guid.NewGuid().ToString("N");

    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 } keys
            || c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long id
            || characters.Find(account, id) is not { } role) return;
        byte[] reply;
        try
        {
            bool valid = OpCode == 1979 ? RawTransfer1979Cn115.IsValidRequestFrame(frame.Span)
                : SkinCloneTransferRequestCn115.IsValidRequestFrame(frame.Span);
            if (!valid || !c.QuestTownId.HasValue || c.QuestAdventure != null || c.QuestDungeonMenu
                || (c.SceneEntrySent && !c.TutorialReturnSent)) throw new InvalidDataException("Town and valid clone request required");
            var body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false);
            var sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            var result = service.Execute(role, $"clone{OpCode}:{instance}:{c.ConnectionId}:{sequence}", OpCode, body);
            reply = result.Response;
            log.Write(ProtocolLogLevel.Info, "AVATARCLONE", $"[SERVER_POLICY] op={OpCode} role={id} replay={result.Replayed}", c.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            reply = [0, 0, 0];
            log.Write(ProtocolLogLevel.Warn, "AVATARCLONE", $"op={OpCode} not applied: {ex.Message}", c.ConnectionId);
        }
        if (reply[0] == 1) await inventory.SendBagsAsync(c, role, ct);
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 avatar conversion", ct);
    }
}
