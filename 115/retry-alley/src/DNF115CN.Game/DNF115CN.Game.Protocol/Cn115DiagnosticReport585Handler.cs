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

namespace DNF115CN.Game.Protocol;

/// <summary>Persists selected-character native C585 reports and acknowledges committed reports.</summary>
public sealed class Cn115DiagnosticReport585Handler(SqliteDiagnosticReport585Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 585;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return;
        try
        {
            if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
                throw new InvalidDataException("C585 missing session material");
            var snapshot = SqliteDiagnosticReport585Store.ParseSnapshot(
                Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span));
            int changed = store.Record(account, character, snapshot.Bytes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info, "DIAGNOSTIC-REPORT",
                $"C585 consumed bytes={snapshot.Bytes.Length} type={snapshot.ReportType} changed={changed}", connection.ConnectionId);
            // The category-1 dispatcher reads a success byte before sub_146C34200
            // reads and discards one u32. [SERVER_POLICY] Return the committed
            // report type after success. Invalid reports receive no receipt.
            byte[] receipt = new byte[5];
            receipt[0] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(receipt.AsSpan(1), snapshot.ReportType);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode,
                Cn115PacketCipher.Transform(keys, OpCode, receipt, encrypt: true)),
                "CN115 committed diagnostic report S585", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "DIAGNOSTIC-REPORT", $"C585 rejected: {ex.Message}", connection.ConnectionId);
        }
    }
}
