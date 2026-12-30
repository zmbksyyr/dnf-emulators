#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

/// <summary>Consumes the current native C279 phase timing report.</summary>
public sealed class Cn115PhaseTimingReport279Handler(SqlitePhaseTimingReport279Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 279;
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
            var snapshot = SqlitePhaseTimingReport279Store.ParseSnapshot(body);
            int changed = store.Record(account, character, snapshot.Bytes, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            log.Write(ProtocolLogLevel.Info, "PHASE-TIMING",
                $"C279 consumed bytes={snapshot.Bytes.Length} phases={snapshot.PhaseCount} nested={snapshot.NestedCount} changed={changed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "PHASE-TIMING", $"C279 rejected: {ex.Message}", connection.ConnectionId);
        }
        return Task.CompletedTask;
    }
}
