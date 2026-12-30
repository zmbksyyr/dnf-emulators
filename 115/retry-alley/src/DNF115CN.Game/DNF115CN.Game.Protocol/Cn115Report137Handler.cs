#nullable enable
using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
namespace DNF115CN.Game.Protocol;
/// <summary>Stores validated C137 raw reports locally without assigning unresolved native meanings.</summary>
public sealed class Cn115Report137Handler(SqliteReport137Store store, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 137;
    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return Task.CompletedTask;
        try
        {
            if (!ReportConfirmCn115.IsValidRequestFrame(frame.Span))
                throw new InvalidDataException("C137 invalid frame geometry");
            if (!ReportConfirmCn115.TryRead(Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span), out var request)
                || request is null)
                throw new InvalidDataException("C137 invalid sender layout or padding");
            string candidates = JsonSerializer.Serialize(request.Candidates);
            var accepted = store.Submit(account, character, request.RawBody, candidates,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            log.Write(ProtocolLogLevel.Info, "REPORT-137",
                $"C137 queued account={account} character={character} report={accepted.ReportId} created={accepted.Created} bytes={request.RawBody.Length} candidates={request.Candidates.Length}", connection.ConnectionId);
            // S137 exists in the pinned client. Its success contract remains unresolved.
            // No response value or native success assertion is invented by local intake.
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or JsonException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "REPORT-137", $"C137 rejected: {ex.Message}", connection.ConnectionId);
        }
        return Task.CompletedTask;
    }
}
