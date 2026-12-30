#nullable enable
using System;
using System.Buffers.Binary;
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

/// <summary>Single-player option tickets on the pinned 15-byte C451 layout.</summary>
public sealed class Cn115AvatarOption451(SqliteInventoryStore store, Cn115Inventory inventory,
    PvfAvatarAbilityCatalog abilities)
{
    // Pinned caller 0x140894140, sender 0x143303DD0 and receiver 0x14088FAE0.
    // Ticket pair, target branch, avatar pair, option. The nonzero branch resolves
    // the avatar inventory and the zero branch resolves an equipped slot.
    public InventoryUseResult Execute(CharacterRecord role, string key, byte[] body)
    {
        if (!role.TutorialCompleted || !AvatarOptionChange451Cn115.TryRead(body, out var req) || req is null
            || req.Word6 > 1 || req.Word0 > short.MaxValue || req.Word8 > short.MaxValue)
            throw new InvalidDataException("Invalid avatar option request");
        var previous = store.FindUse(role.AccountId, role.Id, key, body);
        if (previous is not null) return previous;
        var items = store.List(role.AccountId, role.Id);
        InventoryItemRecord? Owned(byte space, ushort slot, uint item) => items.SingleOrDefault(x =>
            x.Address == new ItemAddress(space, (short)slot) && x.Item == item && x.State.Length == 212
            && BinaryPrimitives.ReadUInt32LittleEndian(x.State.AsSpan(2)) == item);
        var avatar = Owned(req.Word6 == 0 ? (byte)3 : (byte)1, req.Word8, req.Dword10) ?? throw new InvalidDataException("Avatar does not match owned slot");
        var ticket = Owned(0, req.Word0, req.Dword2) ?? throw new InvalidDataException("Ticket does not match owned slot");
        if (inventory.Shape(avatar.Item) != TownEquipmentCn115.Shape.Avatar || ticket.Sockets.Length != 0
            || ticket.Auxiliary.Length != 0 || ticket.Fusion is { Length: > 0 }
            || BinaryPrimitives.ReadUInt32LittleEndian(ticket.State.AsSpan(6)) == 0)
            throw new InvalidDataException("Ineligible avatar or ticket");
        var source = inventory.Equipment(avatar.Item) ?? throw new InvalidDataException("Missing avatar PVF");
        var consumable = inventory.Stackable(ticket.Item) ?? throw new InvalidDataException("Missing ticket PVF");
        var job = inventory.JobToken(role) ?? throw new InvalidDataException("Unknown profession");
        var rule = inventory.Rule(avatar.Item) ?? throw new InvalidDataException("Missing avatar rule");
        if (req.Word6 == 0 && Cn115EquipmentSlots.Type(role, (short)req.Word8, rule.Type) != rule.Type)
            throw new InvalidDataException("Avatar does not match equipped part");
        byte option = req.Byte14;
        if (!Cn115AvatarOptionChanges.IsTicket(consumable)
            || !PvfEquipmentRules.MeetsBaseRequirements(rule, role.Level, job, rule.Type)
            || !PvfAvatarOptions.Allows(source, option, abilities, job)
            || !AllowsTicket(ticket.Item, consumable, source, rule.Type, job, option)
            || BinaryPrimitives.ReadUInt16LittleEndian(avatar.State.AsSpan(11)) == option)
            throw new InvalidDataException("Unchanged or unavailable avatar option");
        var ticketRule = PvfStackableInventoryRules.Read(consumable);
        if (Cn115ItemExpiration.IsExpired(ticket.State, ticketRule.ExpirationLocal, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire))
            throw new InvalidDataException("Expired option ticket");
        var next = avatar.State.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(next.AsSpan(11), option);
        // S451 success: branch, target slot and new option.
        byte[] reply = [1, 0, 0, 0, 0, option];
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1), req.Word6);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(3), req.Word8);
        return store.EnhanceOnce(role.AccountId, role.Id, key, body, avatar, next,
            [new EquipmentMaterialConsumption(ticket, 1)], checked((uint)store.Gold(role.AccountId, role.Id)), 0,
            Array.Empty<EquipmentSharedConsumption>(), reply)
            ?? throw new InvalidDataException("Avatar or ticket changed before commit");
    }

    private static bool AllowsTicket(uint ticketId, PvfContentRecord ticket, PvfContentRecord avatar, string type, string job, byte option)
    {
        if (ticket.Sections.TryGetProperty("[avatar select ability except]", out var exceptions)
            && AvatarDyeRule.Scalars(exceptions).Contains((int)option)) return false;
        if (Cn115AvatarOptionChanges.UsableParts(ticket) is { } limits)
        {
            // Do not compare the inventory slot to an equipment part restriction.
            int part = Enumerable.Range(0, 32).FirstOrDefault(i => Cn115EquipmentSlots.Type((short)i, type) == type, -1) + 1;
            if (part == 0 || part < limits.First || part > limits.Last) return false;
        }
        if (!ticket.Sections.TryGetProperty("[avatar select ability change]", out var matches)
            || matches.ValueKind != JsonValueKind.Array) return false;
        foreach (var row in matches.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 4
                || row[0].ValueKind != JsonValueKind.String || row[1].ValueKind != JsonValueKind.String
                || !row[2].TryGetInt32(out int grade) || !row[3].TryGetInt32(out int mode)) continue;
            // 56.2.17.0: only 2660834 explicitly permits both normal and advanced avatars.
            // Don't interpret mode 1 as a generic upper bound for unrelated tickets.
            bool normalOrAdvanced = ticketId == 2660834 && grade == 2 && mode == 1;
            if (mode != 0 && !normalOrAdvanced) continue;
            if ((row[0].GetString() == "[all]" || row[0].GetString() == job)
                && (row[1].GetString() == "[all]" || row[1].GetString() == type)
                && (normalOrAdvanced
                    ? PvfAvatarRecastCatalog.Number(avatar, "[grade]") is 1 or 2
                    : grade == 0 || grade == PvfAvatarRecastCatalog.Number(avatar, "[grade]"))) return true;
        }
        return false;
    }
}

public sealed class Cn115AvatarOption451Handler(ICharacterStore characters, Cn115Inventory inventory,
    Cn115AvatarOption451 service, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 451;
    private readonly string instance = Guid.NewGuid().ToString("N");
    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || connection.Cn115KeyMaterial is not { Length: 334 } keys
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long id
            || characters.Find(account, id) is not { } role) return;
        byte[] reply;
        try
        {
            if (!AvatarOptionChange451Cn115.IsValidRequestFrame(frame.Span) || !connection.QuestTownId.HasValue
                || connection.QuestAdventure != null || connection.QuestDungeonMenu
                || (connection.SceneEntrySent && !connection.TutorialReturnSent)) throw new InvalidDataException("Town required");
            var body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false);
            var sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]);
            var result = service.Execute(role, $"avatar451:{instance}:{connection.ConnectionId}:{sequence}", body);
            reply = result.Response;
            log.Write(ProtocolLogLevel.Info, "AVATAR451", $"[SERVER_POLICY] role={id} replay={result.Replayed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            reply = [0, 0, 0];
            log.Write(ProtocolLogLevel.Warn, "AVATAR451", "Not applied: " + ex.Message, connection.ConnectionId);
        }
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, reply, encrypt: true)), "CN115 avatar option", ct);
        if (reply[0] == 1) await inventory.SendBagsAsync(connection, role, ct);
    }
}
