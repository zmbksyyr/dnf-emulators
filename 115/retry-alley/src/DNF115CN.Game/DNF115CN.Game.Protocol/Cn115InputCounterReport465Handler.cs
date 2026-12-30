#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Consumes the current native C465 input counter report.</summary>
public sealed class Cn115InputCounterReport465Handler(SqliteInputCounterReport465Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 465;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return Task.CompletedTask;

        try
        {
            byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span);
            var snapshot = SqliteInputCounterReport465Store.ParseSnapshot(body);
            int changed = store.Record(account, character, snapshot.Bytes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info, "INPUT-COUNTER",
                $"C465 consumed bytes={snapshot.Bytes.Length} mode={snapshot.Mode} counter={snapshot.Counter} changed={changed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "INPUT-COUNTER", $"C465 rejected: {ex.Message}", connection.ConnectionId);
        }
        return Task.CompletedTask;
    }
}
