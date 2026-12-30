#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current 0x14350B430/DB90/DD40 send u32 membership index (0..127).
/// S2C(0,402) 0x145030340 clears the same client set then reads count:u8
/// and count byte indices through 0x14350DB90(a3=0), without feedback sends.
/// </summary>
public sealed class Cn115ClientNotice469Handler(SqliteClientNoticeFlagStore store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 469;
    public const ushort NotificationOpCode = 402;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public static uint Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 8 || body[4..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C469 requires u32 plus four zero padding bytes");
        uint flag = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (flag > 127) throw new InvalidDataException("C469 flag outside current client 0..127 range");
        return flag;
    }

    public static byte[] BuildSnapshot(IReadOnlyList<byte> flags)
    {
        if (flags.Count > 128) throw new InvalidDataException("C469 set exceeds128 members");
        byte[] body = new byte[flags.Count + 1]; body[0] = checked((byte)flags.Count);
        int previous = -1;
        for (int i = 0; i < flags.Count; i++)
        {
            if (flags[i] > 127 || flags[i] <= previous)
                throw new InvalidDataException("C469 snapshot must be sorted unique indices0..127");
            body[i + 1] = flags[i]; previous = flags[i];
        }
        return body;
    }

    public async Task SendSnapshotAsync(GameConnectionState connection, long account, long character, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId != account || connection.Session.SelectedCharacterId != character)
            return;
        if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
            throw new InvalidDataException("C469 no current session keys");
        byte[] body = BuildSnapshot(store.Read(account, character));
        await connection.Sink.SendAsync(GamePacketCn115.Seal(0, NotificationOpCode,
            Cn115PacketCipher.Transform(keys, NotificationOpCode, body, encrypt: true)),
            "CN115 saved client notice flags S402", ct).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info, "CLIENT-NOTICE", $"S402 owner={character} count={body[0]} plaintext={Convert.ToHexString(body)}", connection.ConnectionId);
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character)
            return;
        try
        {
            uint flag = Parse(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            bool changed = store.Add(account, character, flag);
            log.Write(ProtocolLogLevel.Info, "CLIENT-NOTICE", $"C469 owner={character} flag={flag} changed={changed}", connection.ConnectionId);
            // [SERVER_POLICY] Publish authoritative set through its evidenced
            // notification owner, never invent a same-number S469 acknowledgement.
            await SendSnapshotAsync(connection, account, character, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "CLIENT-NOTICE", $"C469 rejected: {ex.Message}", connection.ConnectionId);
        }
    }
}
