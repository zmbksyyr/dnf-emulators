#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Current native C2257 changed-only 82-byte opaque selection snapshot.</summary>
public sealed class Cn115SelectionListSnapshot2257Handler(SqliteSelectionListSnapshot2257Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 2257;
    public const int LogicalBytes = 82;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;
    public readonly record struct Snapshot(byte Header, byte Count, byte[] Bytes, string Sha256);

    public static Snapshot Parse(ReadOnlySpan<byte> body)
    {
        // Current shared IDB sub_144C5AC50 calls SetOpcode(0x8D1), compares
        // an 82-byte state buffer, then writes all 82 bytes only on change.
        // Native initializes [0,10] followed by ten 8-byte opaque slots.
        // The cipher body can be padded to 96 bytes; never infer slot semantics.
        if ((body.Length != LogicalBytes && body.Length != 96)
            || body[LogicalBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C2257 length/padding mismatch");
        if (body[0] != 0 || body[1] != 10)
            throw new InvalidDataException("C2257 native fixed header mismatch");
        var bytes = body[..LogicalBytes].ToArray();
        return new(bytes[0], bytes[1], bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return Task.CompletedTask;
        try
        {
            Snapshot snapshot = Parse(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            int changed = store.Record(account, character, snapshot.Bytes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info, "SELECTION-SNAPSHOT", $"C2257 consumed bytes=82 slots=10 changed={changed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "SELECTION-SNAPSHOT", $"C2257 rejected: {ex.Message}", connection.ConnectionId);
        }
        // The current cat0/2257 reader is an independent resource/config reader;
        // no C2257 response is sent or associated with this C2S snapshot.
        return Task.CompletedTask;
    }
}
