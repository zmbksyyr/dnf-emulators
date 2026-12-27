#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115BootstrapOptions
{
    // Native options constructor abf700, verified writes at ac07bd..ac080a.
    public byte AvatarPresetInitialCount { get; set; } = 1;
    public string AvatarPresetTailHex { get; set; } = "FFFF0000";
    public string AvatarPresetRecordOpaqueHex { get; set; } = "000000000000";
}

public sealed partial class Cn115Inventory
{
    public Cn110AvatarPresets? AvatarPresets { get; set; }
}

public sealed partial class Cn110AvatarPresets(Cn110AvatarPresetStore store, SqliteInventoryStore items, ICharacterStore characters,
    Cn115Inventory inventory, Func<uint, PvfContentRecord?> find, Func<string, string> expand,
    Cn115BootstrapOptions options, IProtocolLog log)
{
    readonly string instance = Guid.NewGuid().ToString("N");
    static readonly Regex Maximum = new(@"最多[^\d]{0,24}(\d+)\s*个", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    public static bool IsExpansionTicket(PvfContentRecord? script) =>
        script != null &&
        script.Sections.TryGetProperty("[action type]", out var action) &&
        action.ValueKind == System.Text.Json.JsonValueKind.Array && action.GetArrayLength() == 1 &&
        action[0].ValueKind == System.Text.Json.JsonValueKind.Array && action[0].GetArrayLength() == 1 &&
        action[0][0].ValueKind == System.Text.Json.JsonValueKind.String && action[0][0].GetString() == "[add avatar preset]" &&
        PvfStackableInventoryRules.Read(script).Type == "[etc]";
    public IEnumerable<IGameMessageHandler> Handlers() => new ushort[] { 1585, 1586, 1587, 2096 }.Select(op => new Handler(op, this));

    public static (byte Page, byte[] Name) ParseRename(ReadOnlySpan<byte> body)
    {
        if (body.Length < 5) throw new InvalidDataException("Invalid preset rename extent");
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
        if (length is < 1 or > 64 || length + 5 > body.Length || body.Slice(5, (int)length).Contains((byte)0))
            throw new InvalidDataException("Invalid preset name");
        return (body[0], body.Slice(5, (int)length).ToArray());
    }

    public static (byte First, byte Second) ParseSwap(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2 || body[0] == body[1]) throw new InvalidDataException("Invalid preset swap");
        return (body[0], body[1]);
    }

    public static byte[] RenameResult(byte page, byte[] name)
    {
        byte[] response = new byte[6 + name.Length]; response[0] = 1; response[1] = page;
        BinaryPrimitives.WriteInt32LittleEndian(response.AsSpan(2), name.Length); name.CopyTo(response, 6); return response;
    }

    public (byte Page, AvatarPresetBinding[] Bindings, InventoryItemRecord[] Items) ParseSave(CharacterRecord character, ReadOnlySpan<byte> body)
    {
        if (body.Length is not (218 or 224)) throw new InvalidDataException("Invalid preset save extent");
        var owned = inventory.Items(character); var bindings = new List<AvatarPresetBinding>(); var used = new List<InventoryItemRecord>();
        for (byte position = 0; position < 12; position++)
        {
            var main = Resolve(body.Slice(2 + position * 9, 9), position);
            var appearance = Resolve(body.Slice(2 + (position + 12) * 9, 9), position);
            if (main == null) { if (appearance != null) throw new InvalidDataException("Appearance requires a base avatar"); continue; }
            if (appearance != null && (!inventory.IsClone(main.Item) || inventory.IsClone(appearance.Item) || appearance.Address.Space != 1 || main.Instance == appearance.Instance))
                throw new InvalidDataException("Invalid clone appearance in preset");
            bindings.Add(new(position, main.Instance, appearance?.Instance)); used.Add(main); if (appearance != null) used.Add(appearance);
        }
        return (body[1], bindings.ToArray(), used.ToArray());

        InventoryItemRecord? Resolve(ReadOnlySpan<byte> reference, byte position)
        {
            uint selector = BinaryPrimitives.ReadUInt32LittleEndian(reference.Slice(1));
            uint slot = BinaryPrimitives.ReadUInt32LittleEndian(reference.Slice(5));
            if (reference[0] == 0 || slot == uint.MaxValue) return null;
            if (selector > 1 || slot > 32767) throw new InvalidDataException("Invalid preset source address");
            var address = new ItemAddress(selector == 0 ? (byte)3 : (byte)1, (short)slot);
            var item = owned.SingleOrDefault(row => row.Address == address) ?? throw new InvalidDataException("Unowned preset source");
            if (item.Sockets.Length is not (0 or 30) || inventory.Shape(item.Item) != TownEquipmentCn115.Shape.Avatar ||
                !inventory.CanPlace(character, item, new(3, position)) ||
                Cn115ItemExpiration.IsExpired(item.State, null, items.Clock.GetUtcNow(), inventory.ItemsNeverExpire))
                throw new InvalidDataException("Preset source is not wearable at this part");
            return item;
        }
    }

    public byte[] BuildAll(CharacterRecord character, AvatarPresetSnapshot snapshot)
    {
        byte[] tail = Convert.FromHexString(options.AvatarPresetTailHex);
        if (tail.Length != 4) throw new InvalidDataException("Invalid preset tail");
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream);
        writer.Write(snapshot.State.Active); writer.Write(snapshot.State.Capacity);
        foreach (var page in snapshot.Pages) WritePage(writer, character, page);
        writer.Write(tail); return stream.ToArray();
    }

    public byte[] BuildOne(CharacterRecord character, AvatarPresetPage page)
    {
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream); WritePage(writer, character, page); return stream.ToArray();
    }

    void WritePage(BinaryWriter writer, CharacterRecord character, AvatarPresetPage page)
    {
        byte[] opaque = Convert.FromHexString(options.AvatarPresetRecordOpaqueHex);
        if (opaque.Length != 6 || page.Index > 9 || page.Name.Length > 64) throw new InvalidDataException("Invalid preset page");
        writer.Write(page.Index); writer.Write(page.Name.Length); writer.Write(page.Name); writer.Write((byte)12);
        var owned = inventory.Items(character).ToDictionary(row => row.Instance);
        for (byte position = 0; position < 12; position++)
        {
            var binding = page.Bindings.SingleOrDefault(row => row.Position == position);
            InventoryItemRecord? item = binding != null && owned.TryGetValue(binding.MainInstance, out var main) ? main : null;
            InventoryItemRecord? appearance = item != null && binding?.AppearanceInstance is long look && owned.TryGetValue(look, out var found) ? found : null;
            if (item != null && (item.State.Length != 212 || item.Sockets.Length is not (0 or 30))) throw new InvalidDataException("Invalid saved preset item");
            writer.Write(position); writer.Write(item?.Item ?? uint.MaxValue); writer.Write(appearance?.Item ?? uint.MaxValue);
            writer.Write(item == null ? (ushort)0 : BinaryPrimitives.ReadUInt16LittleEndian(item.State.AsSpan(11)));
            writer.Write(opaque); writer.Write(item?.Sockets.Length == 30 ? item.Sockets : new byte[30]);
            writer.Write(item == null ? ushort.MaxValue : checked((ushort)item.Address.Slot)); writer.Write(item?.Address.Space ?? (byte)0);
        }
    }

    public async Task RestoreAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity(); if (!Owns(connection, stamp, character)) return;
        var snapshot = store.Read(character.AccountId, character.Id) ?? throw new InvalidDataException("Preset owner missing");
        await Send(connection, stamp, 0, 1585, BuildAll(character, snapshot), ct);
    }

    async Task HandleAsync(ushort op, GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (op == 1586) { await HandleWearAsync(connection, frame, ct); return; }
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account is not long account || stamp.Character is not long id || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        var character = characters.Find(account, id); if (character == null) return;
        // Native dispatch validates these frame sizes before decrypting.
        if (op == 1585 ? frame.Length is < 29 or > 93 || (frame.Length - 13) % 16 != 0 : frame.Length != (op == 1587 ? 21 : 237)) return;
        byte[] response;
        byte[]? committedResponse = null;
        try
        {
            RequireTown(connection);
            byte[] body = Cn115PacketCipher.Transform(keys, op, frame.Span.Slice(13), false);
            var state = store.Read(account, id)!.State; byte page; byte[] request;
            byte[]? name = null; byte? swap = null; AvatarPresetBinding[]? bindings = null; InventoryItemRecord[]? expected = null;
            if (op == 1585)
            {
                (page, name) = ParseRename(body); response = RenameResult(page, name); request = body[..(5 + name.Length)];
            }
            else if (op == 1587)
            {
                (page, var other) = ParseSwap(body); swap = other; response = [1, page, other]; request = body[..2];
            }
            else { page = body[1]; response = [1]; request = body[..218]; }
            byte[] identity = new byte[request.Length + 2]; BinaryPrimitives.WriteUInt16LittleEndian(identity, op); request.CopyTo(identity, 2);
            string key = Cn110AppearanceWireReplayR138.PresetKey(account, id, op, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), request);
            if (!Owns(connection, stamp, character)) return;
            var result = items.FindUse(account, id, key, identity);
            if (result == null)
            {
                if (op == 2096) (page, bindings, expected) = ParseSave(character, body);
                result = store.Change(account, id, key, identity, state, page, response, name, swap, bindings, expected)
                    ?? throw new InvalidDataException("Preset changed or source is no longer owned");
            }
            response = result.Response;
            committedResponse = response;
            if (op == 2096 && Owns(connection, stamp, character))
            {
                var updated = store.Read(account, id)!;
                await Send(connection, stamp, 0, 1587, BuildOne(character, updated.Pages.Single(row => row.Index == page)), ct);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        { log.Write(ProtocolLogLevel.Warn, "AVATAR-PRESET", ex.Message, connection.ConnectionId); response = committedResponse ?? [0, 19, 0]; }
        await Send(connection, stamp, 1, op, response, ct);
        if (response[0] == 1 && op is 1585 or 1587 && Owns(connection, stamp, character)) await RestoreAsync(connection, character, ct);
    }

    public async Task<bool> TryExpandAsync(GameConnectionState connection, CharacterRecord character, EtcItemCn115.Request request,
        byte[] identity, ushort sequence, CancellationToken ct)
    {
        if (request.Action != 213) return false;
        var stamp = connection.Session.ReadIdentity(); if (!Owns(connection, stamp, character)) return true;
        byte[] response;
        try
        {
            RequireTown(connection);
            if (request.SourceSpace != 0) throw new InvalidDataException("Preset ticket requires the ordinary bag");
            string key = Cn110GeneralDurableWireReplayR400.AvatarPresetCapacity(character.AccountId, character.Id, sequence, identity);
            var receipt = items.FindUse(character.AccountId, character.Id, key, identity);
            if (receipt == null)
            {
                var source = inventory.Items(character).SingleOrDefault(row => row.Address == new ItemAddress(0, request.SourceSlot)) ?? throw new InvalidDataException("Missing preset ticket");
                var script = find(source.Item) ?? throw new InvalidDataException("Missing preset ticket PVF");
                if (!Cn110AccountItemRules.Strings(script, "[action type]").Contains("[add avatar preset]")) throw new InvalidDataException("Not a preset expansion ticket");
                var requirements = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
                string explain = string.Join(" ", Cn110AccountItemRules.Strings(script, "[explain]").Select(expand));
                var match = Maximum.Match(explain); var levels = Cn110AccountItemRules.Values(script, "[minimum level]");
                if (!match.Success || !int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int maximum) || maximum is < 1 or > 10 ||
                    levels.Length != 1 || !levels[0].TryGetInt32(out int level) || level < 0 || character.Level < level || source.State.Length != 212 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item) throw new InvalidDataException("Invalid preset ticket rule");
                if (Cn115ItemExpiration.IsExpired(source.State, PvfStackableInventoryRules.Read(script).ExpirationLocal, items.Clock.GetUtcNow(), inventory.ItemsNeverExpire)) throw new InvalidDataException("Expired preset ticket");
                var state = store.Read(character.AccountId, character.Id)!.State;
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
                if (state.Capacity >= maximum || count == 0) throw new InvalidDataException("Maximum preset capacity or empty ticket");
                if (requirements.Jobs.Length != 0 && !requirements.Jobs.Contains("[all]") && !requirements.Jobs.Contains(inventory.JobToken(character)))
                    throw new InvalidDataException("Preset ticket job requirement failed");
                long now = items.Clock.GetUtcNow().ToUnixTimeMilliseconds();
                InventoryUseCooldown? cooldown = requirements.CooldownMilliseconds == 0 ? null
                    : new("avatar-preset", now, checked(now + requirements.CooldownMilliseconds));
                byte[]? remaining = count == 1 ? null : (byte[])source.State.Clone();
                if (remaining != null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
                if (!Owns(connection, stamp, character)) return true;
                receipt = items.UseOnce(character.AccountId, character.Id, key, identity, source, remaining, [], EtcItemCn115.Result(request),
                    cooldown: cooldown, avatarPreset: new(state, checked((byte)(state.Capacity + 1)), options.AvatarPresetInitialCount)) ?? throw new InvalidDataException("Preset capacity, cooldown or ticket changed");
            }
            response = receipt.Response;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        { log.Write(ProtocolLogLevel.Warn, "AVATAR-PRESET", ex.Message, connection.ConnectionId); response = EtcItemCn115.Result(request, 1); }
        await Send(connection, stamp, 1, 507, response, ct);
        if (response[0] == 1 && Owns(connection, stamp, character))
        { await inventory.SendBagsAsync(connection, character, ct); if (Owns(connection, stamp, character)) await RestoreAsync(connection, character, ct); }
        return true;
    }

    static void RequireTown(GameConnectionState connection)
    {
        if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent)) throw new InvalidDataException("Avatar presets require town");
    }
    static bool Owns(GameConnectionState connection, LogicalSession.IdentityStamp stamp, CharacterRecord character) => connection.Session.Owns(stamp) && stamp.Account == character.AccountId && stamp.Character == character.Id;
    static Task Send(GameConnectionState connection, LogicalSession.IdentityStamp stamp, byte category, ushort op, byte[] body, CancellationToken ct)
    {
        if (!connection.Session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 } keys) return Task.CompletedTask;
        return connection.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(keys, op, body, true)), "CN110 avatar preset editing", ct);
    }
    sealed class Handler(ushort op, Cn110AvatarPresets service) : IGameMessageHandler
    { public byte Category => 1; public ushort OpCode => op; public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct) => service.HandleAsync(op, connection, frame, ct); }
}
