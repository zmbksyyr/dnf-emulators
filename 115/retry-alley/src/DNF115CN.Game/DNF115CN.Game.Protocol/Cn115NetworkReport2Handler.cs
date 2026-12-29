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

/// <summary>Current C2 network-state advisory report; never opens a supplied endpoint.</summary>
public sealed class Cn115NetworkReport2Handler(SqliteNetworkReport2Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 2;
    public const int MaximumTextBytes = 1024;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;
    public readonly record struct Report(byte Kind, uint FieldA, uint FieldB, ushort FieldC, uint FieldD, int TextBytes, string TextSha256);

    public static Report Parse(ReadOnlySpan<byte> body)
    {
        // Shared current IDB sub_143899270 -> sub_151301CBF, SetOpcode site
        // 0x151302588: u8,u32,u32,u16,u32,string-u32-byte-length. NOT fixed32B.
        // [SERVER_POLICY] Accept proven kinds1..6, bound opaque text to1024B.
        // Keep opaque field names, no guessed IP/port/token semantics.
        if (body.Length < 19) throw new InvalidDataException("C2 short prefix");
        byte kind = body[0];
        if (kind is < 1 or > 6) throw new InvalidDataException("C2 unsupported kind");
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(body[15..]);
        if (length > MaximumTextBytes) throw new InvalidDataException("C2 text bound exceeded");
        int logical = checked(19 + (int)length);
        // C2 uses the current 16B cipher block; only exact logical or padded size.
        int padded = (logical + 15) & ~15;
        if ((body.Length != logical && body.Length != padded)
            || body[logical..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C2 length/padding mismatch");
        var text = body.Slice(19, (int)length);
        // Native strlen excludes the terminator; embedded NUL cannot be emitted.
        if (text.IndexOf((byte)0) >= 0) throw new InvalidDataException("C2 embedded NUL");
        return new(kind, BinaryPrimitives.ReadUInt32LittleEndian(body[1..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[5..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[9..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[11..]), (int)length,
            Convert.ToHexString(SHA256.HashData(text)).ToLowerInvariant());
    }

    public static byte[] Success() => new byte[] { 1 };

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The sender is also reachable from login, not only after character select.
        if (connection.Session.AccountId is not long account || account <= 0
            || connection.Session.State < SessionState.Authenticated) return;
        try
        {
            Report report = Parse(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            int changed = store.Record(account, report.Kind, report.FieldA, report.FieldB,
                report.FieldC, report.FieldD, report.TextBytes, report.TextSha256,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info, "NETWORK-REPORT", $"C2 kind={report.Kind} textBytes={report.TextBytes} changed={changed}", connection.ConnectionId);
            // sub_144F72AF0 success!=0 consumes no additional fields. Never send
            // errors7/65 (those provoke client state actions12/13), nor cat0/2.
            await Cn115AvatarFamilyWire.SendAsync(connection, OpCode, Success(), "NETWORK-REPORT2-SUCCESS", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "NETWORK-REPORT", $"C2 rejected: {ex.Message}", connection.ConnectionId);
        }
    }
}
