#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Consumes the empty C1270 emitted by sub_145048C20's periodic timer.</summary>
public sealed class Cn115PeriodicProbe1270Handler(SqlitePeriodicProbe1270Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1270;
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
            if (body.Length != 0)
                throw new InvalidDataException("C1270 requires an empty body");
            int count = store.Record(account, character, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            connection.Session.Touch();
            // [SERVER_POLICY] The traced sender supplies a periodic liveness
            // sample. S0/1270 updates CustomAbility records. Its causal relation
            // to this request is unproven, so this handler consumes the probe.
            log.Write(ProtocolLogLevel.Info, "PERIODIC-PROBE",
                $"C1270 consumed character={character} received={count}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "PERIODIC-PROBE", $"C1270 rejected: {ex.Message}", connection.ConnectionId);
        }
        return Task.CompletedTask;
    }
}
