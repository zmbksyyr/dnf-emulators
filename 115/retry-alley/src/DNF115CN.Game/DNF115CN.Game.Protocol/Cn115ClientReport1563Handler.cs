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

namespace DNF115CN.Game.Protocol;

/// <summary>Current native C1563 count/key/value upload, without an invented reply.</summary>
public sealed class Cn115ClientReport1563Handler(SqliteClientReport1563Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1563;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public static SqliteClientReport1563Store.Entry[] Parse(ReadOnlySpan<byte> body)
    {
        // sub_1409E95D0 writes u32 count followed by count pairs of u32.
        // Native map iteration emits only nonzero values not yet reported.
        // The observed logical 28B report is transmitted as a 32B cipher body;
        // current cipher framing pads to the next 16B boundary with zeroes.
        // [SERVER_POLICY] Bound the advisory upload and durable key set to 64.
        if (body.Length < 4) throw new InvalidDataException("C1563 missing count");
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (count is 0 or > SqliteClientReport1563Store.MaximumKeys)
            throw new InvalidDataException("C1563 count outside1..64");
        int logical = checked(4 + 8 * (int)count);
        int padded = checked((logical + 15) & ~15);
        if ((body.Length != logical && body.Length != padded)
            || body[logical..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1563 count/length/padding mismatch");
        var entries = new SqliteClientReport1563Store.Entry[(int)count];
        var keys = new HashSet<uint>();
        for (int index = 0; index < entries.Length; index++)
        {
            int offset = 4 + index * 8;
            uint key = BinaryPrimitives.ReadUInt32LittleEndian(body[offset..]);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(body[(offset + 4)..]);
            if (!keys.Add(key) || value == 0)
                throw new InvalidDataException("C1563 duplicate key or zero native value");
            entries[index] = new(key, value);
        }
        return entries;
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
            var entries = Parse(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            int changed = store.Record(account, character, entries, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info, "CLIENT-REPORT", $"C1563 count={entries.Length} changed={changed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "CLIENT-REPORT", $"C1563 rejected: {ex.Message}", connection.ConnectionId);
        }
        // Current S2C registries have no C1563 owner; persistence is the effect.
        return Task.CompletedTask;
    }
}
