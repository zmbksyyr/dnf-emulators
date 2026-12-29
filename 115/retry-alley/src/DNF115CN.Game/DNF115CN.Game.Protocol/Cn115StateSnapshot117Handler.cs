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

/// <summary>Current native C117 one-way state snapshot, with exact serialized widths.</summary>
public sealed class Cn115StateSnapshot117Handler(SqliteStateSnapshot117Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 117;
    public const int LogicalBytes = 51;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;
    public readonly record struct Snapshot(ushort Field0, ushort Field1, uint Clock, uint Field2,
        ulong Wide0, ushort Word0, ushort Word1, ushort Word2, ushort Word3, ushort Word4,
        ushort Word5, ushort Word6, ulong Wide1, uint Field3, byte[] Bytes, string Sha256);

    public static Snapshot Parse(ReadOnlySpan<byte> body)
    {
        // Current IDB: sub_145489920 -> sub_1511F229B, hidden SetOpcode117.
        // Native writes 2*u16,u32=0,u32,u8=0,u32,u64,7*u16,u64,u32 =51B.
        // The historical56B estimate is ciphertext padding, not logical layout.
        if ((body.Length != LogicalBytes && body.Length != 56)
            || body[LogicalBytes..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C117 length/padding mismatch");
        if (BinaryPrimitives.ReadUInt32LittleEndian(body[4..]) != 0 || body[12] != 0)
            throw new InvalidDataException("C117 native reserved fields must be zero");
        var bytes = body[..LogicalBytes].ToArray();
        return new(BinaryPrimitives.ReadUInt16LittleEndian(body),
            BinaryPrimitives.ReadUInt16LittleEndian(body[2..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[13..]),
            BinaryPrimitives.ReadUInt64LittleEndian(body[17..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[25..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[27..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[29..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[31..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[33..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[35..]),
            BinaryPrimitives.ReadUInt16LittleEndian(body[37..]),
            BinaryPrimitives.ReadUInt64LittleEndian(body[39..]),
            BinaryPrimitives.ReadUInt32LittleEndian(body[47..]),
            bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character) return Task.CompletedTask;
        try
        {
            Snapshot snapshot = Parse(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            int changed = store.Record(account, character, snapshot.Bytes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info, "STATE-SNAPSHOT", $"C117 consumed bytes=51 changed={changed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "STATE-SNAPSHOT", $"C117 rejected: {ex.Message}", connection.ConnectionId);
        }
        // No registered S2C117 owner in the current baseline; do not invent ACK.
        return Task.CompletedTask;
    }
}
