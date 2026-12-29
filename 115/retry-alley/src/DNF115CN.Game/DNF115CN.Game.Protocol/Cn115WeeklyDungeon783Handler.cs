#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>Native adventurer weekly-dungeon display layout C783 / S708.</summary>
public sealed class Cn115WeeklyDungeon783Handler(
    SqliteWeeklyDungeonLayoutStore store, PvfExplorerClubCatalog catalog, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 783;
    public const ushort NotificationOpCode = 708;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public static byte[] ParseRequest(ReadOnlySpan<byte> body, IReadOnlySet<byte> allowed)
    {
        // Current shared IDB sub_141075E30/sub_141075EC0 write mode0 and
        // ten bytes. Opcode783 uses slot13, padded to two eight-byte blocks.
        if ((body.Length != 11 && body.Length != 16) || body[0] != 0
            || body[11..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C783 mode/length/padding mismatch");
        byte[] slots = body.Slice(1, 10).ToArray();
        foreach (byte value in slots)
            if (value != byte.MaxValue && !allowed.Contains(value))
                throw new InvalidDataException("C783 type outside current PVF weekly dungeon config");
        return slots;
    }

    public static byte[] BuildSnapshot(ReadOnlySpan<byte> slots, IReadOnlySet<byte> allowed)
    {
        if (slots.Length != 10)
            throw new InvalidDataException("S708 requires ten slots");
        // Current sub_145010EC0 reads10 bytes, then u32/2-byte rows and
        // u32/23-byte rows. [SERVER_POLICY] Both auxiliary lists are empty
        // until their business sources are established.
        byte[] body = new byte[18];
        for (int index = 0; index < 10; index++)
            body[index] = allowed.Contains(slots[index]) ? slots[index] : byte.MaxValue;
        return body;
    }

    public async Task SendSnapshotAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId != account || connection.Session.SelectedCharacterId != character)
            return;
        if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
            throw new InvalidDataException("C783 missing session material");
        byte[] body = BuildSnapshot(store.Read(account, character), catalog.WeeklyDungeonTypes);
        await connection.Sink.SendAsync(GamePacketCn115.Seal(0, NotificationOpCode,
            Cn115PacketCipher.Transform(keys, NotificationOpCode, body, encrypt: true)),
            "CN115 saved weekly dungeon layout S708", ct).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info, "WEEKLY-DUNGEON",
            $"S708 account={account} character={character} slots={Convert.ToHexString(body.AsSpan(0, 10))}", connection.ConnectionId);
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character)
            return;
        try
        {
            byte[] slots = ParseRequest(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span), catalog.WeeklyDungeonTypes);
            int changed = store.Save(account, character, slots, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info, "WEEKLY-DUNGEON",
                $"C783 consumed bytes=11 account={account} character={character} changed={changed}", connection.ConnectionId);
            await SendSnapshotAsync(connection, account, character, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "WEEKLY-DUNGEON", $"C783 rejected: {ex.Message}", connection.ConnectionId);
        }
    }
}
