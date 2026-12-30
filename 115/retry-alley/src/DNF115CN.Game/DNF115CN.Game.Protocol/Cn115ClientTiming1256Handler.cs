#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Current 9B client timing upload; intentionally no invented S2C acknowledgement.</summary>
public sealed class Cn115ClientTiming1256Handler(SqliteClientTimingStore store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1256;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;
    public readonly record struct Report(byte OpaqueTag, uint Marker, uint Elapsed);
    public static Report Parse(ReadOnlySpan<byte> body)
    {
        // 143AEE768/143AEE7D9/143FC89E8 raw writer copies nine bytes.
        // The current sender sets marker1/2/3 and records clock deltas; the
        // first byte has no proven initializer, and remains opaque.
        if ((body.Length != 9 && body.Length != 12)
            || body.Length < 9 || body[9..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1256 requires9B with at most3 zero block-padding bytes");
        uint marker = BinaryPrimitives.ReadUInt32LittleEndian(body[1..]);
        if (marker is < 1 or > 3) throw new InvalidDataException("C1256 unknown timing marker");
        return new(body[0], marker, BinaryPrimitives.ReadUInt32LittleEndian(body[5..]));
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
            Report report = Parse(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            bool changed = store.Record(account, character, report.OpaqueTag, report.Marker,
                report.Elapsed, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info, "CLIENT-TIMING", $"C1256 marker={report.Marker} elapsed={report.Elapsed} opaqueTag={report.OpaqueTag} changed={changed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "CLIENT-TIMING", $"C1256 rejected: {ex.Message}", connection.ConnectionId);
        }
        // There is no C1256 handler in either current client S2C registry.
        // Durable state is the intended effect, not an invented wire reply.
        return Task.CompletedTask;
    }
}
