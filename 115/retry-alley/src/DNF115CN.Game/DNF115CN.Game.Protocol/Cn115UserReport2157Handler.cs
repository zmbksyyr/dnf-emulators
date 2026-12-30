#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
namespace DNF115CN.Game.Protocol;
/// <summary>Accepts native reports into the local durable moderation queue.</summary>
public sealed class Cn115UserReport2157Handler(SqliteUserReport2157Store store, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 2157;
    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return Task.CompletedTask;
        try
        {
            if (!UserReportRequestCn115.IsValidRequestFrame(frame.Span))
                throw new InvalidDataException("C2157 requires exactly 1200 bytes in a valid category1 opcode2157 frame");
            if (!UserReportRequestCn115.TryRead(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span), out var request)
                || request is null)
                throw new InvalidDataException("C2157 requires exactly 1200 bytes");
            var accepted = store.Submit(account, character, request.Payload, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            log.Write(ProtocolLogLevel.Info, "USER-REPORT",
                $"C2157 queued account={account} character={character} report={accepted.ReportId} created={accepted.Created} bytes={request.Payload.Length}", connection.ConnectionId);
            // The current sender closes its window after sending. No S2157 wire
            // contract has been proved, so this handler does not invent an acknowledgement.
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "USER-REPORT", $"C2157 rejected: {ex.Message}", connection.ConnectionId);
        }
        return Task.CompletedTask;
    }
}
