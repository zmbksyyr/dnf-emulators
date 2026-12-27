#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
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
    public int GoldCarryExpansionCost { get; set; } = 5000000;
    // Five presentation bytes observed in the registered 1.1.0 server config.
    public string GoldCarryStateOpaqueHex { get; set; } = "3e745e7a40";
}

public sealed partial class Cn115Inventory
{
    public Cn110GoldCarry? GoldCarry { get; set; }
}

public sealed class Cn110GoldCarry : IGameMessageHandler
{
    readonly Cn110GoldCarryStore store;
    readonly ICharacterStore characters;
    readonly Cn115Inventory inventory;
    readonly Cn115BootstrapOptions options;
    readonly IProtocolLog log;
    readonly byte[] opaque;
    readonly string instance = Guid.NewGuid().ToString("N");
    public byte Category => 1;
    public ushort OpCode => 972;

    public Cn110GoldCarry(Cn110GoldCarryStore store, ICharacterStore characters, Cn115Inventory inventory,
        Cn115BootstrapOptions options, IProtocolLog log)
    {
        this.store = store; this.characters = characters; this.inventory = inventory; this.options = options; this.log = log;
        opaque = Convert.FromHexString(options.GoldCarryStateOpaqueHex);
        if (opaque.Length != 5) throw new InvalidDataException("Invalid gold carry presentation bytes");
    }

    public static byte Parse(ReadOnlySpan<byte> body)
    {
        // Native 171b980 reads byte1; other input bytes are opaque.
        if (body.Length != 8 || body[1] is < 1 or > 16) throw new InvalidDataException("Invalid gold carry request");
        return body[1];
    }

    public static byte[] Result(bool success, byte tier)
    {
        if (tier > 16) throw new InvalidDataException("Invalid gold carry tier");
        byte[] body = new byte[8]; body[0] = success ? (byte)1 : (byte)0;
        if (success) body[1] = tier;
        else { BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), 19); body[3] = tier; BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), 2); }
        return body;
    }

    public async Task RestoreAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!Owns(connection, stamp, character)) return;
        byte tier = store.Tier(character.AccountId, character.Id) ?? throw new InvalidDataException("Gold carry owner missing");
        byte[] body = new byte[16]; body[0] = tier; opaque.CopyTo(body, 1);
        await Send(connection, stamp, 0, 938, body, "CN115 saved gold carry tier", ct);
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var stamp = connection.Session.ReadIdentity();
        if (!connection.Session.Owns(stamp) || frame.Length != 21 || connection.Cn115KeyMaterial is not { Length: 334 } keys ||
            stamp.Account is not long account || stamp.Character is not long id) return;
        var character = characters.Find(account, id); if (character == null) return;
        bool success = false;
        try
        {
            if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
                throw new InvalidDataException("Gold carry expansion requires town");
            byte[] request = Cn115PacketCipher.Transform(keys, 972, frame.Span.Slice(13), false);
            byte target = Parse(request);
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            string key = Cn110AccountUnlockWireReplayR145.GoldCarry(account, id, sequence, request);
            if (!Owns(connection, stamp, character)) return;
            var receipt = store.Expand(account, id, key, target, options.GoldCarryExpansionCost, Result(true, target));
            success = receipt != null;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        { log.Write(ProtocolLogLevel.Warn, "GOLD-CARRY", ex.Message, connection.ConnectionId); }
        if (!Owns(connection, stamp, character)) return;
        byte tier = store.Tier(account, id) ?? throw new InvalidDataException("Gold carry owner missing");
        await Send(connection, stamp, 1, 972, Result(success, tier), "CN115 gold carry expansion result", ct);
        if (!Owns(connection, stamp, character)) return;
        await RestoreAsync(connection, character, ct);
        if (success && Owns(connection, stamp, character)) await inventory.SendBagsAsync(connection, character, ct);
    }

    static bool Owns(GameConnectionState connection, LogicalSession.IdentityStamp stamp, CharacterRecord character) =>
        connection.Session.Owns(stamp) && stamp.Account == character.AccountId && stamp.Character == character.Id;

    static Task Send(GameConnectionState connection, LogicalSession.IdentityStamp stamp, byte category, ushort op, byte[] body, string description, CancellationToken ct)
    {
        if (!connection.Session.Owns(stamp) || connection.Cn115KeyMaterial is not { Length: 334 } keys) return Task.CompletedTask;
        // C972 is exactly8B and N938 exactly16B; generic preference padding would alter this layout.
        return connection.Sink.SendAsync(GamePacketCn115.Seal(category, op, Cn115PacketCipher.Transform(keys, op, body, true)), description, ct);
    }
}
