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

/// <summary>Current native C194 fixed-prefix runtime metrics snapshot.</summary>
public sealed class Cn115RuntimeMetricsSnapshot194Handler(SqliteRuntimeMetricsSnapshot194Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 194;
    public const int FixedBytes = 361;
    public const int MaximumBytes = 392;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;
    public readonly record struct Snapshot(byte[] Bytes, string Sha256);

    public static Snapshot Parse(ReadOnlySpan<byte> body)
    {
        // Current shared IDB sub_14645C080 emits SetOpcode(0xC2) = C194.
        // The current a3=0 sender path is 361B. a3!=0 appends count:u8 followed
        // by at most six 5-byte opaque records. The cipher body is padded to16.
        // Preserve fields as opaque: their values are derived from runtime
        // scheduler/window state and are not semantically named by this policy.
        if (body.Length < FixedBytes || body[20] != 8)
            throw new InvalidDataException("C194 length/padding mismatch");
        int count=0;
        int logical=FixedBytes;
        if(body.Length>FixedBytes && body[FixedBytes]!=0)
        {
            count=body[FixedBytes];
            if(count>6)throw new InvalidDataException("C194 optional record count exceeds six");
            logical=checked(FixedBytes+1+5*count);
        }
        int padded=checked((logical+15)&~15);
        if((body.Length!=logical&&body.Length!=padded)||body[logical..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("C194 length/padding mismatch");
        var bytes=body[..logical].ToArray();
        return new(bytes,Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(connection.Session.State!=SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character) return Task.CompletedTask;
        try
        {
            Snapshot snapshot=Parse(Cn115AvatarFamilyWire.OpenBody(connection,OpCode,frame.Span));
            int changed=store.Record(account,character,snapshot.Bytes,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info,"RUNTIME-METRICS",$"C194 consumed bytes={snapshot.Bytes.Length} changed={changed}",connection.ConnectionId);
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn,"RUNTIME-METRICS",$"C194 rejected: {ex.Message}",connection.ConnectionId);
        }
        // Cat0/194 is an independent restore operation; no S2C acknowledgement
        // or invented runtime metric semantics are attached to this report.
        return Task.CompletedTask;
    }
}
