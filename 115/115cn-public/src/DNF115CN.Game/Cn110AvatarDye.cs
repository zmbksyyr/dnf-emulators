#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110AvatarDye(ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory,
    Func<uint, PvfContentRecord?> stackables, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
    public sealed record Request(short DyeSlot, short AvatarSlot);
    readonly string instance = Guid.NewGuid().ToString("N");
    static readonly string[] Metadata = ["[dye type]", "[dye info]", "[impossible contents]", "[item category]"];
    public byte Category => 1;
    public ushort OpCode => 490;

    public static Request Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length is not (8 or 16) || body[4..].IndexOfAnyExcept((byte)0) >= 0) throw new InvalidDataException("Invalid avatar dye request extent");
        short dye = BinaryPrimitives.ReadInt16LittleEndian(body), avatar = BinaryPrimitives.ReadInt16LittleEndian(body[2..]);
        if (dye < 0 || avatar < 0) throw new InvalidDataException("Invalid avatar dye address");
        return new(dye, avatar);
    }

    public static byte[] Success(short slot, byte[] appearance)
    {
        if (slot < 0 || appearance.Length != 4) throw new InvalidDataException("Invalid avatar dye result");
        byte[] body = new byte[11]; body[0] = 1; BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(1), slot);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(3), 4); appearance.CopyTo(body, 7); return body;
    }

    public static ushort Color(PvfContentRecord dye, PvfContentRecord avatar)
    {
        int[] type = Numbers(dye, "[dye type]"), info = Numbers(dye, "[dye info]"), enabled = Numbers(avatar, "[enable dye]");
        if (type.Length != 1 || type[0] != 1 || info.Length != 2 || info[0] is < 0 or > 65535 || info[1] == 0 || enabled.Length < 1 || enabled[0] != 1)
            throw new InvalidDataException("Unsupported current-PVF dye or avatar rule");
        return (ushort)info[0];
    }

    static int[] Numbers(PvfContentRecord source, string key) => Cn110AccountItemRules.Values(source, key).Select(Cn110AccountItemRules.Number).ToArray();

    public InventoryUseResult Use(CharacterRecord character, string key, byte[] identity)
    {
        var request = Parse(identity);
        // The reference hashes the original8/16B request, including its zero padding.
        var replay = store.FindUse(character.AccountId, character.Id, key, identity); if (replay != null) return replay;
        var owned = store.List(character.AccountId, character.Id);
        var dye = owned.SingleOrDefault(row => row.Address == new ItemAddress(0, request.DyeSlot)) ?? throw new InvalidDataException("Missing owned dye");
        var avatar = owned.SingleOrDefault(row => row.Address == new ItemAddress(1, request.AvatarSlot)) ?? throw new InvalidDataException("Missing unworn owned avatar");
        var script = stackables(dye.Item) ?? throw new InvalidDataException("Missing dye PVF");
        var rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire); var slots = PvfStackableInventoryRules.Read(script);
        if (rule.Type != "[dye]" || !Cn115StackableSlots.CanPlace(slots, request.DyeSlot, options) || dye.State.Length != 212 ||
            BinaryPrimitives.ReadUInt32LittleEndian(dye.State.AsSpan(2)) != dye.Item || BinaryPrimitives.ReadUInt32LittleEndian(dye.State.AsSpan(6)) == 0 ||
            dye.Sockets.Length != 0 || dye.Auxiliary.Length != 0 || dye.Fusion is { Length: > 0 } || dye.AvatarSuffix != 0 ||
            character.Level < rule.MinimumLevel || rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character)) ||
            rule.Package.Length != 0 || rule.Hp != null || rule.Mp != null || rule.Cure != null || rule.Sanity != null || rule.UnhandledSections.Any(field => !Metadata.Contains(field)) ||
            Cn115ItemExpiration.IsExpired(dye.State, rule.ExpirationLocal, store.Clock.GetUtcNow(), inventory.ItemsNeverExpire)) throw new InvalidDataException("Dye is unavailable");
        if (avatar.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(avatar.State.AsSpan(2)) != avatar.Item ||
            avatar.Auxiliary.Length is not (0 or 4) || inventory.IsClone(avatar.Item) || inventory.Shape(avatar.Item) != TownEquipmentCn115.Shape.Avatar ||
            !inventory.CanPlace(character, avatar, avatar.Address) || Cn115ItemExpiration.IsExpired(avatar.State, null, store.Clock.GetUtcNow(), inventory.ItemsNeverExpire))
            throw new InvalidDataException("Avatar cannot be dyed");
        ushort color = Color(script, inventory.AvatarOptionSource(avatar.Item) ?? throw new InvalidDataException("Missing avatar PVF"));
        byte[] appearance = avatar.Auxiliary.Length == 4 ? (byte[])avatar.Auxiliary.Clone() : new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(appearance, color);
        // Native a1f020 passes no cooldown update here, even though common rules are read.
        return store.EnhanceOnce(character.AccountId, character.Id, key, identity, avatar, avatar.State, [new(dye, 1)],
            checked((uint)store.Gold(character.AccountId, character.Id)), 0, [], Success(request.AvatarSlot, appearance), replacementAuxiliary: appearance)
            ?? throw new InvalidDataException("Dye or avatar changed before commit");
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || stamp.Account is not long account || stamp.Character is not long id || frame.Length is not (21 or 29) || connection.Cn115KeyMaterial is not { Length: 334 } keys) return;
        var character = characters.Find(account, id); if (character == null) return;
        byte[] response;
        try
        {
            if (connection.QuestAdventure != null || connection.QuestDungeonMenu || connection.SceneEntrySent && !connection.TutorialReturnSent) throw new InvalidDataException("Avatar dye requires town");
            byte[] body = Cn115PacketCipher.Transform(keys, 490, frame.Span.Slice(13), false);
            if (!connection.Session.Owns(stamp)) return;
            string key = Cn110AppearanceWireReplayR138.DyeKey(account, id, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11)), body);
            response = Use(character, key, body).Response;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or SqliteException or OverflowException)
        { log.Write(ProtocolLogLevel.Warn, "AVATAR-DYE", ex.Message, connection.ConnectionId); response = new byte[3]; }
        if (!connection.Session.Owns(stamp)) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 490, Cn115PacketCipher.Transform(keys, 490, response, true)), "CN110 avatar dye committed result", ct);
        if (response[0] != 1 || !connection.Session.Owns(stamp)) return;
        try { await inventory.SendBagsAsync(connection, character, ct); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or SqliteException)
        { log.Write(ProtocolLogLevel.Warn, "AVATAR-DYE", "Committed; refresh failed: " + ex.Message, connection.ConnectionId); }
    }
}
