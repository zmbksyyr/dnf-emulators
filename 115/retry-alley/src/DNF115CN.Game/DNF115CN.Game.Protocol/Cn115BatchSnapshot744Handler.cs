#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Current native C744 fixed 824-byte initialization snapshot.</summary>
public sealed class Cn115BatchSnapshot744Handler(SqliteBatchSnapshot744Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 744;
    public const int LogicalBytes = 824;
    public const int RowCount = 41;
    public const int RowBytes = 20;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public readonly record struct Snapshot(uint Header, byte[] Bytes, string Sha256);

    public static Snapshot Parse(ReadOnlySpan<byte> body)
    {
        // Current IDB sub_1465E4C30 calls SetOpcode(744), then writes 824 bytes:
        // one native header dword followed by 41 fixed 20-byte opaque entries.
        // The cipher may pad the 824 logical bytes to 832; padding must be zero.
        if ((body.Length != LogicalBytes && body.Length != 832)
            || body[LogicalBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C744 length/padding mismatch");
        var bytes = body[..LogicalBytes].ToArray();
        return new(BinaryPrimitives.ReadUInt32LittleEndian(bytes), bytes,
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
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
            log.Write(ProtocolLogLevel.Info, "BATCH-SNAPSHOT", $"C744 consumed bytes=824 rows=41 changed={changed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "BATCH-SNAPSHOT", $"C744 rejected: {ex.Message}", connection.ConnectionId);
        }
        // The current cat0/744 parser is an independent resource/config reader,
        // not a proven acknowledgement for this C2S initialization snapshot.
        return Task.CompletedTask;
    }
}
