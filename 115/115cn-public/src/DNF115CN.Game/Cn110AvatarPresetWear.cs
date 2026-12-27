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
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115BootstrapOptions
{
    public string AvatarPresetApplyOpaqueHex { get; set; } = "00000000";
}

public sealed partial class Cn110AvatarPresets
{
    public static (byte Page, bool Reset) ParseApply(ReadOnlySpan<byte> body)
    {
        // Native16dfae0 accepts the compact3B and extended6B forms, plus16B padding.
        if (body.Length is 3 or 16 && body[2] == 1) return (body[1], true);
        if (body.Length is 6 or 16 && body[..4].IndexOfAnyExcept((byte)0) < 0 && body[5] <= 1) return (body[4], body[5] == 1);
        int prefix = body.Length == 3 ? 3 : 4;
        if (body.Length is 3 or 16 && body[2] == 0 && body[..prefix].IndexOfAnyExcept((byte)0) >= 0) return (body[1], false);
        throw new InvalidDataException("Invalid preset apply/reset request");
    }

    public byte[] ApplyResult(byte page, bool reset)
    {
        byte[] opaque = Convert.FromHexString(options.AvatarPresetApplyOpaqueHex);
        if (opaque.Length != 4) throw new InvalidDataException("Invalid preset apply presentation");
        byte[] result = new byte[8]; result[0] = 1; opaque.CopyTo(result, 1); result[5] = page; result[6] = reset ? (byte)1 : (byte)0; return result;
    }

    public AvatarPresetWear PlanWear(CharacterRecord character, AvatarPresetPage page)
    {
        var relevant = inventory.Items(character).Where(row => row.Address.Space == 1 || row.Address.Space == 3 && row.Address.Slot is >= 0 and <= 11).ToArray();
        var map = relevant.ToDictionary(row => row.Instance); var selected = new Dictionary<byte, InventoryItemRecord>();
        foreach (var binding in page.Bindings)
        {
            if (!map.TryGetValue(binding.MainInstance, out var main) || !Wearable(main, binding.Position)) throw new InvalidDataException("Saved preset avatar is unavailable");
            selected.Add(binding.Position, main);
        }
        var desiredIds = selected.Values.Select(row => row.Instance).ToHashSet();
        foreach (var binding in page.Bindings)
        {
            if (binding.AppearanceInstance is long look)
            {
                var main = selected[binding.Position];
                if (!map.TryGetValue(look, out var appearance) || !Wearable(appearance, binding.Position) ||
                    (appearance.Address.Space != 1 && (appearance.Address.Space != 3 || desiredIds.Contains(look))) ||
                    !inventory.IsClone(main.Item) || inventory.IsClone(appearance.Item))
                    throw new InvalidDataException("Saved clone appearance is unavailable");
            }
        }
        var occupied = relevant.Where(row => row.Address.Space == 1 && !desiredIds.Contains(row.Instance)).Select(row => (int)row.Address.Slot).ToHashSet();
        var moves = new List<EquipmentRelocation>(); int free = 0; int last = inventory.AvatarLastSlot(character);
        foreach (var old in relevant.Where(row => row.Address.Space == 3 && !desiredIds.Contains(row.Instance)).OrderBy(row => row.Address.Slot))
        {
            while (free <= last && occupied.Contains(free)) free++;
            if (free > last) throw new InvalidDataException("Full avatar bag prevents preset switch");
            occupied.Add(free); moves.Add(new(old, new(1, checked((short)free++))));
        }
        foreach (var pair in selected)
        {
            var target = new ItemAddress(3, pair.Key);
            if (pair.Value.Address != target) moves.Add(new(pair.Value, target));
        }
        return new(relevant, moves.ToArray(), page.Bindings, items.AppearanceLinks(character.AccountId, character.Id));

        bool Wearable(InventoryItemRecord row, byte position) => position < 12 && row.Sockets.Length is 0 or 30 &&
            inventory.CanPlace(character, row, new(3, position)) && inventory.Shape(row.Item) == DNF115CN.Protocol.Game.TownEquipmentCn115.Shape.Avatar &&
            !Cn115ItemExpiration.IsExpired(row.State, null, items.Clock.GetUtcNow(), inventory.ItemsNeverExpire);
    }

    async Task HandleWearAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account is not long account || stamp.Character is not long id || frame.Length != 29 || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        var character = characters.Find(account, id); if (character == null) return;
        byte[] response;
        byte[]? committedResponse = null;
        try
        {
            RequireTown(connection);
            var (page, reset) = ParseApply(Cn115PacketCipher.Transform(keys, 1586, frame.Span.Slice(13), false));
            byte[] identity = [50, 6, page, reset ? (byte)1 : (byte)0];
            string key = Cn110AppearanceWireReplayR138.PresetWearKey(account, id, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), page, reset);
            var result = items.FindUse(account, id, key, identity);
            if (result == null)
            {
                var snapshot = store.Read(account, id)!;
                var saved = snapshot.Pages.SingleOrDefault(row => row.Index == page) ?? throw new InvalidDataException("Preset index is not unlocked");
                response = ApplyResult(page, reset);
                if (!Owns(connection, stamp, character)) return;
                result = reset ? store.Change(account, id, key, identity, snapshot.State, page, response, reset: true)
                    : store.Wear(account, id, key, identity, snapshot.State, page, PlanWear(character, saved), response);
                if (result == null) throw new InvalidDataException("Preset or equipped avatar changed");
            }
            response = result.Response;
            committedResponse = response;
            if (Owns(connection, stamp, character))
            {
                if (reset)
                {
                    var current = store.Read(account, id)!;
                    await Send(connection, stamp, 0, 1587, BuildOne(character, current.Pages.Single(row => row.Index == page)), ct);
                }
                else
                {
                    await inventory.SendBagsAsync(connection, character, ct);
                    if (Owns(connection, stamp, character)) await inventory.RefreshAsync(connection, character, ct);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException || committedResponse != null && ex is InvalidOperationException)
        { log.Write(ProtocolLogLevel.Warn, "AVATAR-PRESET", ex.Message, connection.ConnectionId); response = committedResponse ?? [0, 19, 0]; }
        await Send(connection, stamp, 1, 1586, response, ct);
        if (response[0] == 1 && Owns(connection, stamp, character)) await RestoreAsync(connection, character, ct);
    }
}
