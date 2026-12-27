#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Inventory
{
    internal PvfContentRecord? AvatarOptionSource(uint item) => content.FindEquipment(item);
    internal bool AvatarOptionIsFixed(uint item) =>
        PvfAvatarOptions.HasNoSelection(content.FindEquipment(item) ?? throw new InvalidDataException("Missing avatar PVF"), avatarAbilities);
    internal bool AvatarOptionAllowed(uint item, ushort option, string? job = null) => option <= 255 &&
        PvfAvatarOptions.Allows(content.FindEquipment(item) ?? throw new InvalidDataException("Missing avatar PVF"), (byte)option, avatarAbilities, job);
}

public sealed class Cn110AvatarOptionBox(ICharacterStore characters, SqliteInventoryStore store,
    Cn115Inventory inventory, Func<uint, PvfContentRecord?> stackables, IProtocolLog log) : IGameMessageHandler
{
    public sealed record Request(short BoxSlot, uint BoxItem, ushort Location, short Slot, uint Item, byte Option)
    {
        public bool Free => BoxSlot == -1 && BoxItem == uint.MaxValue;
        public ItemAddress Address => new(Location == 0 ? (byte)3 : (byte)1, Slot);
    }
    public sealed record BoxRule(string Job, string Part, int Grade, bool AtMost);
    public sealed class Rejection(ushort error, string message) : Exception(message) { public ushort Error { get; } = error; }
    readonly string instance = Guid.NewGuid().ToString("N");
    static readonly string[] Metadata = ["[avatar select ability change]", "[need material]", "[impossible contents]", "[purchase limit]", "[icon marks]", "[not settable]", "[item category]", "[mileage item version]", "[action usable place]"];
    public byte Category => 1;
    public ushort OpCode => 451;

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 16) throw new InvalidDataException("Invalid avatar option request extent");
        var request = new Request(BinaryPrimitives.ReadInt16LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2)),
            BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6)), BinaryPrimitives.ReadInt16LittleEndian(body.Slice(8)),
            BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(10)), body[14]);
        // Native16df360 accepts location0(equipped) or2(avatar bag), not ordinary inventory space numbers.
        if ((!request.Free && (request.BoxSlot < 0 || request.BoxItem is 0 or > int.MaxValue)) || request.Location is not (0 or 2) ||
            request.Slot < 0 || request.Item is 0 or > int.MaxValue) throw new InvalidDataException("Invalid avatar option source or target");
        return request;
    }

    public static byte[] Identity(Request request)
    {
        byte[] body = new byte[15]; BinaryPrimitives.WriteInt16LittleEndian(body, request.BoxSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2), request.BoxItem); BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6), request.Location);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(8), request.Slot); BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(10), request.Item); body[14] = request.Option; return body;
    }

    public static byte[] Success(Request request)
    {
        byte[] body = new byte[8]; body[0] = 1; BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), request.Location);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(3), request.Slot); body[5] = request.Option; return body;
    }

    public static byte[] Failure(ushort error)
    {
        byte[] body = new byte[8]; BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error); return body;
    }

    public static BoxRule Rule(PvfContentRecord box)
    {
        var values = Cn110AccountItemRules.Values(box, "[avatar select ability change]");
        if (values.Length != 4 || values[0].ValueKind != System.Text.Json.JsonValueKind.String || values[1].ValueKind != System.Text.Json.JsonValueKind.String ||
            values[2].ValueKind != System.Text.Json.JsonValueKind.Number || !values[2].TryGetInt32(out int grade) || grade < 0 ||
            values[3].ValueKind != System.Text.Json.JsonValueKind.Number || !values[3].TryGetInt32(out int mode) || mode is < 0 or > 1)
            throw new Rejection(22, "Missing supported avatar option box rule");
        return new(values[0].GetString()!, values[1].GetString()!, grade, mode == 1);
    }

    public static void CheckTarget(BoxRule box, PvfContentRecord source, PvfEquipmentRules.Rule avatar)
    {
        if (box.Job != "[all]" && !avatar.Jobs.Contains("[all]") && !avatar.Jobs.Contains(box.Job)) throw new Rejection(254, "Box job does not match avatar");
        if (box.Part != "[all]" && box.Part != avatar.Type) throw new Rejection(253, "Box part does not match avatar");
        var values = Cn110AccountItemRules.Values(source, "[rarity]");
        if (values.Length > 1 || values.Length == 1 && (values[0].ValueKind != System.Text.Json.JsonValueKind.Number || !values[0].TryGetInt32(out _) || values[0].GetInt32() < 0)) throw new InvalidDataException("Invalid avatar rarity");
        int grade = checked((values.Length == 0 ? 0 : values[0].GetInt32()) + 1);
        if (box.Grade != 0 && (box.AtMost ? grade > box.Grade : grade != box.Grade)) throw new Rejection(252, "Box grade does not match avatar");
        RequireSelectable(source);
    }

    static void RequireSelectable(PvfContentRecord source)
    {
        if (!source.Sections.TryGetProperty("[avatar select ability]", out _) && !source.Sections.TryGetProperty("[ability case index]", out _))
            throw new Rejection(251, "Avatar has no selectable options");
    }

    public InventoryUseResult Use(CharacterRecord character, string key, Request request)
    {
        byte[] identity = Identity(request);
        var replay = store.FindUse(character.AccountId, character.Id, key, identity); if (replay != null) return replay;
        var owned = store.List(character.AccountId, character.Id);
        var target = owned.SingleOrDefault(row => row.Address == request.Address && row.Item == request.Item) ?? throw new InvalidDataException("Owned avatar changed");
        if (target.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2)) != target.Item ||
            target.State[109] != 0 || Cn110InventorySortLocks.Locked(target.State) ||
            inventory.Shape(target.Item) != TownEquipmentCn115.Shape.Avatar || !inventory.CanPlace(character, target, target.Address) ||
            Cn115ItemExpiration.IsExpired(target.State, null, store.Clock.GetUtcNow(), inventory.ItemsNeverExpire)) throw new InvalidDataException("Avatar cannot be used");
        var source = inventory.AvatarOptionSource(target.Item) ?? throw new InvalidDataException("Missing avatar PVF"); RequireSelectable(source);
        if (inventory.AvatarOptionIsFixed(target.Item)) throw new Rejection(251, "Avatar has no selectable options");
        string? job = inventory.JobToken(character);
        ushort current = BinaryPrimitives.ReadUInt16LittleEndian(target.State.AsSpan(11));
        var materials = new List<EquipmentMaterialConsumption>(); InventoryUseCooldown? cooldown = null;
        if (request.Free)
        {
            if (inventory.AvatarOptionAllowed(target.Item, current, job)) throw new Rejection(22, "A selected ability requires an adjustment box");
        }
        else
        {
            if (current == request.Option) throw new Rejection(22, "Avatar already has the selected ability");
            var box = owned.SingleOrDefault(row => row.Address == new ItemAddress(0, request.BoxSlot) && row.Item == request.BoxItem)
                ?? throw new Rejection(22, "Owned adjustment box changed");
            if (box.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(box.State.AsSpan(2)) != box.Item ||
                BinaryPrimitives.ReadUInt32LittleEndian(box.State.AsSpan(6)) == 0) throw new Rejection(22, "Empty adjustment box");
            var script = stackables(box.Item) ?? throw new Rejection(22, "Missing adjustment box PVF");
            CheckTarget(Rule(script), source, inventory.Rule(target.Item) ?? throw new InvalidDataException("Missing avatar rule"));
            var requirements = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
            if (requirements.Package.Length != 0 || requirements.Hp != null || requirements.Mp != null || requirements.Cure != null || requirements.Sanity != null ||
                requirements.UnhandledSections.Any(field => !Metadata.Contains(field))) throw new InvalidDataException("Unsupported avatar option box effect");
            if (character.Level < requirements.MinimumLevel || requirements.Jobs.Length != 0 && !requirements.Jobs.Contains("[all]") && !requirements.Jobs.Contains(inventory.JobToken(character)) ||
                Cn115ItemExpiration.IsExpired(box.State, requirements.ExpirationLocal, store.Clock.GetUtcNow(), inventory.ItemsNeverExpire))
                throw new InvalidDataException("Adjustment box cannot be used");
            long now = store.Clock.GetUtcNow().ToUnixTimeMilliseconds();
            cooldown = new(requirements.CooldownGroup is int group ? $"group:{group}" : $"item:{box.Item}", now, checked(now + requirements.CooldownMilliseconds));
            materials.Add(new(box, 1));
        }
        if (!inventory.AvatarOptionAllowed(target.Item, request.Option, job)) throw new InvalidDataException("Invalid selected avatar ability");
        byte[] replacement = (byte[])target.State.Clone(); BinaryPrimitives.WriteUInt16LittleEndian(replacement.AsSpan(11), request.Option);
        return store.EnhanceOnce(character.AccountId, character.Id, key, identity, target, replacement, materials,
            checked((uint)store.Gold(character.AccountId, character.Id)), 0, [], Success(request), cooldown: cooldown)
            ?? throw new InvalidDataException("Avatar, box or cooldown changed before commit");
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account is not long account || stamp.Character is not long id || frame.Length != 29 || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        var character = characters.Find(account, id); if (character == null) return;
        byte[] response; Request? request = null;
        try
        {
            if (connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.SceneEntrySent && !connection.TutorialReturnSent) throw new InvalidDataException("Avatar adjustment requires town");
            request = Parse(Cn115PacketCipher.Transform(keys, 451, frame.Span.Slice(13), false));
            if (!connection.Session.Owns(stamp)) return;
            string key = Cn110AppearanceWireReplayR138.OptionKey(account, id, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), request);
            response = Use(character, key, request).Response;
        }
        catch (Exception ex) when (ex is Rejection or InvalidDataException or ArgumentException or OverflowException or SqliteException)
        { log.Write(ProtocolLogLevel.Warn, "AVATAR-OPTION", ex.Message, connection.ConnectionId); response = Failure(ex is Rejection rejection ? rejection.Error : (ushort)17); }
        if (!connection.Session.Owns(stamp)) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 451, Cn115PacketCipher.Transform(keys, 451, response, true)), "CN110 avatar option committed result", ct);
        if (response[0] != 1 || request == null || !connection.Session.Owns(stamp)) return;
        try
        {
            await inventory.SendBagsAsync(connection, character, ct);
            if (request.Location == 0 && connection.Session.Owns(stamp)) await inventory.RefreshAsync(connection, character, ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or SqliteException)
        { log.Write(ProtocolLogLevel.Warn, "AVATAR-OPTION", "Committed; refresh failed: " + ex.Message, connection.ConnectionId); }
    }
}
