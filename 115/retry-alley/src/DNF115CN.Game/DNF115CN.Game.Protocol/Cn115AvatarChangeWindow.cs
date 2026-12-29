#nullable enable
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

/// <summary>One-shot rare-avatar window. All selected slots and ticket consumption commit together.</summary>
public sealed class Cn115AvatarChangeWindow(SqliteInventoryStore store, Cn115Inventory inventory,
    PvfAvatarAbilityCatalog abilities, PvfGameContent live)
{
    private static bool IsTicket(PvfContentRecord ticket)
    {
        var action = PvfUpgradeTicket.Values(ticket, "[action type]");
        return action.Length == 2 && action[0].ValueKind == JsonValueKind.String
            && action[0].GetString() == "[one shot change avatar]" && action[1].ValueKind == JsonValueKind.Number
            && action[1].TryGetInt32(out int mode) && mode == 0;
    }

    private static bool IsRare(PvfContentRecord entry)
    {
        return entry.Sections.TryGetProperty("[rarity]", out _) && PvfAvatarRecastCatalog.Number(entry, "[rarity]") == 2
            && !entry.Sections.TryGetProperty("[impossible compound]", out _)
            && !entry.Sections.TryGetProperty("[impossible disjoint]", out _)
            && (!entry.Sections.TryGetProperty("[impossible contents]", out var blocked)
                || !blocked.EnumerateArray().Any(row => row.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.String
                    && v.GetString() is "compound" or "[compound]" or "disjoint" or "[disjoint]")))
            && !PvfUpgradeTicket.Values(entry, "[item category]").Any(v => v.ValueKind == JsonValueKind.String
                && v.GetString() is "clear avatar" or "random clear avatar");
    }

    private sealed record Table(HashSet<uint> Inputs, Dictionary<(string Job, int Generation), List<uint>> Outputs);
    private readonly Lazy<Table> catalog = new(() => ReadCatalog(live));

    private static Table ReadCatalog(PvfGameContent pvf)
    {
        var valid = new HashSet<uint>();
        var output = new Dictionary<(string, int), List<uint>>();
        string section = "", kind = "";
        foreach (var token in pvf.Documents.Tokens("etc/chn_rareavatarcondition.etc").EnumerateArray())
        {
            var v = token[1];
            if (token[0].GetInt32() == 3) { section = v.GetString()!; if (section == "[input rare avatar list]") kind = ""; }
            else if (section == "[type]") kind = v.GetString()!;
            else if (kind == "one shot change" && section == "[item index]" && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out uint id)) valid.Add(id);
        }
        var jobs = new List<string>(); int generation = 0;
        foreach (var token in pvf.Documents.Tokens("etc/chn_bindcuberareavatarlist.etc").EnumerateArray())
        {
            var v = token[1];
            if (token[0].GetInt32() == 3)
            {
                section = v.GetString()!;
                if (section is "[job group]" or "[/job group]") jobs.Clear();
                if (section is "[generation group]" or "[/generation group]") generation = 0;
                if (section is "[type group]" or "[/type group]") kind = "";
            }
            else if (section == "[generation]") generation = v.GetInt32();
            else if (section == "[usable job]") jobs.Add(v.GetString()!);
            else if (section == "[type]") kind = v.GetString()!;
            else if (section == "[item index]" && kind == "a type" && generation > 0
                && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out uint item) && valid.Contains(item))
            {
                foreach (string job in jobs)
                {
                    if (!output.TryGetValue((job, generation), out var choices)) output[(job, generation)] = choices = new();
                    choices.Add(item);
                }
            }
        }
        if (valid.Count == 0 || output.Count == 0) throw new InvalidDataException("Missing one-shot generation rules");
        return new(valid, output);
    }

    private bool ValidStack(InventoryItemRecord stack, DateTime? expiry, DateTimeOffset now) =>
        stack.Address.Space == 0 && stack.Address.Slot >= 2 && stack.State.Length == 212
        && stack.Auxiliary.Length == 0 && stack.Sockets.Length == 0 && stack.Fusion is not { Length: > 0 }
        && BinaryPrimitives.ReadUInt32LittleEndian(stack.State.AsSpan(2)) == stack.Item
        && BinaryPrimitives.ReadUInt32LittleEndian(stack.State.AsSpan(6)) != 0
        && !Cn115ItemExpiration.IsExpired(stack.State, expiry, now, inventory.ItemsNeverExpire);

    public InventoryUseResult Execute(CharacterRecord role, string key, byte[] body)
    {
        if (!role.TutorialCompleted || !RawTransfer1873Cn115.TryRead(body, out var req) || req is null
            || req.Raw1 < 2 || req.Raw1 > short.MaxValue || req.Raw5 == 0 || req.Raw22 != 255 || req.Raw23 != 255 || req.Raw32 != 0)
            throw new InvalidDataException("Invalid rare avatar change request");
        var identity = req.RawLogicalBody.ToArray(); identity[0] = 0;
        var prior = store.FindUse(role.AccountId, role.Id, key, identity);
        if (prior != null) return prior;
        var items = store.List(role.AccountId, role.Id);
        var ticket = items.SingleOrDefault(x => x.Address == new ItemAddress(0, (short)req.Raw1))
            ?? throw new InvalidDataException("Missing change ticket");
        var def = inventory.Stackable(ticket.Item) ?? throw new InvalidDataException("Unknown change ticket");
        if (!IsTicket(def)) throw new InvalidDataException("Wrong change ticket");
        var now = DateTimeOffset.UtcNow;
        var rule = PvfConsumableRules.Read(def, inventory.ItemsNeverExpire);
        string job = inventory.JobToken(role) ?? throw new InvalidDataException("Unknown profession");
        if (role.Level < rule.MinimumLevel || !ValidStack(ticket, rule.ExpirationLocal, now)
            || (rule.Jobs.Length > 0 && !rule.Jobs.Contains(job) && !rule.Jobs.Contains("[all]")))
            throw new InvalidDataException("Unavailable rare avatar change ticket");
        // [SERVER_POLICY] Direct PVF generation, A variant. The one-shot input
        // condition is separate from the single-piece changeavatarreference rules.
        var table = catalog.Value;
        if (!table.Outputs.TryGetValue((job, req.Raw5), out var candidates))
            throw new InvalidDataException("No rare avatar series for that job and generation");
        List<EquipmentReplacement> changes = new();
        var seen = new HashSet<ushort>();
        // The receiver reads a 67-byte payload after the success flag. The last
        // 7-byte slot is reserved; empty slots must be zero, not request sentinels.
        var reply = new byte[68]; reply[0] = 1;
        for (short part = 0; part < 8; part++)
        {
            ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(identity.AsSpan(6 + 2 * part));
            byte option = identity[24 + part];
            if (slot == ushort.MaxValue && option == 0) continue;
            if (slot > short.MaxValue || !seen.Add(slot)) throw new InvalidDataException("Invalid or repeated avatar slot");
            var source = items.SingleOrDefault(x => x.Address == new ItemAddress(1, (short)slot))
                ?? throw new InvalidDataException("Missing rare avatar in selected bag slot");
            string type = Cn115EquipmentSlots.Type(part) ?? throw new InvalidDataException("Unsupported avatar part");
            if (!table.Inputs.Contains(source.Item) || source.State.Length != 212 || source.Fusion is { Length: > 0 }
                || source.Sockets.Length > 65536 || source.Auxiliary.Length > 65536
                || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item
                || (!inventory.ItemsNeverExpire && BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(56)) is not (0 or uint.MaxValue))
                || inventory.Shape(source.Item) != TownEquipmentCn115.Shape.Avatar
                || inventory.Equipment(source.Item) is not { } entry || !IsRare(entry)
                || inventory.Rule(source.Item) is not { } sourceRule
                || !PvfEquipmentRules.MeetsBaseRequirements(sourceRule, role.Level, job, type))
                throw new InvalidDataException("Invalid rare avatar input, part or job");
            var choices = candidates.Distinct().Where(id => inventory.Rule(id) is { } destRule
                && PvfEquipmentRules.MeetsBaseRequirements(destRule, role.Level, job, type)
                && inventory.Shape(id) == TownEquipmentCn115.Shape.Avatar
                && inventory.Equipment(id) is { } dest && IsRare(dest)
                && PvfAvatarOptions.Allows(dest, option, abilities, job)).Take(2).ToArray();
            if (choices.Length != 1 || choices[0] == source.Item)
                throw new InvalidDataException("Missing, unchanged or ambiguous rare avatar result");
            uint id = choices[0];
            var next = source.State.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(next.AsSpan(2), id);
            BinaryPrimitives.WriteUInt16LittleEndian(next.AsSpan(11), option);
            changes.Add(new(source, next));
            var destination = reply.AsSpan(5 + 7 * part, 7);
            BinaryPrimitives.WriteUInt16LittleEndian(destination, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(destination[2..], id);
            destination[6] = option;
        }
        if (changes.Count == 0) throw new InvalidDataException("Choose at least one rare avatar");
        uint remaining = (uint)changes.Count;
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(1), remaining);
        // One per part. The shop purchase price on the event ticket is not a second use cost.
        List<EquipmentMaterialConsumption> payment = new();
        foreach (var stack in items.Where(x => x.Item == ticket.Item && ValidStack(x, rule.ExpirationLocal, now))
                     .OrderByDescending(x => x.Instance == ticket.Instance).ThenBy(x => x.Address.Slot))
        {
            var count = Math.Min(remaining, BinaryPrimitives.ReadUInt32LittleEndian(stack.State.AsSpan(6)));
            payment.Add(new(stack, count));
            remaining -= count;
            if (remaining == 0) break;
        }
        if (remaining != 0) throw new InvalidDataException("Insufficient one-shot change tickets");
        return store.EnhanceOnce(role.AccountId, role.Id, key, identity, null, null, payment,
            checked((uint)store.Gold(role.AccountId, role.Id)), 0, Array.Empty<EquipmentSharedConsumption>(), reply,
            replacements: changes) ?? throw new InvalidDataException("Rare avatars or tickets changed before commit");
    }
}

public sealed class Cn115AvatarChangeWindowHandler(ICharacterStore characters, Cn115Inventory inventory,
    Cn115AvatarChangeWindow service, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 1873;
    private readonly string instance = Guid.NewGuid().ToString("N");
    public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 } keys
            || c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long id
            || characters.Find(account, id) is not { } role) return;
        byte[] reply;
        try
        {
            if (!RawTransfer1873Cn115.IsValidRequestFrame(frame.Span) || !c.QuestTownId.HasValue
                || c.QuestAdventure != null || c.QuestDungeonMenu || (c.SceneEntrySent && !c.TutorialReturnSent))
                throw new InvalidDataException("Town and valid one-shot request required");
            var body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false);
            var sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            var result = service.Execute(role, $"change1873:{instance}:{c.ConnectionId}:{sequence}", body);
            reply = result.Response;
            log.Write(ProtocolLogLevel.Info, "AVATAR1873", $"[SERVER_POLICY] role={id} replay={result.Replayed}", c.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            reply = [0, 0, 0];log.Write(ProtocolLogLevel.Warn, "AVATAR1873", "Not applied: " + ex.Message, c.ConnectionId);
        }
        if (reply[0] == 1) await inventory.SendBagsAsync(c, role, ct);
        await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 rare avatar conversion", ct);
    }
}
