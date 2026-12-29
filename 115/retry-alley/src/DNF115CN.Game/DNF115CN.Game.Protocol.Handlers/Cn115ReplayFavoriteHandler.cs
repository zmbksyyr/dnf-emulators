#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>C840 mutations and C841 query proven by pinned native readers.</summary>
public sealed class Cn115ReplayFavoriteHandler(ushort opcode, SqliteReplayFavoriteStore store, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode { get; } = opcode is 840 or 841 ? opcode : throw new ArgumentOutOfRangeException(nameof(opcode));

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (!ReplayFavoriteCn115.IsValidRequestFrame(frame.Span, OpCode)) return;
        long revision = connection.Session.SelectionRevision;
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character
            || connection.LiveCn115KeyMaterial is not { Length: 334 } keys) return;
        var selection = Cn115TitleSync.CaptureSelection(connection);
        bool Current() => !ct.IsCancellationRequested && !Cn115GuildConnectionLifetime.IsInvalid(connection)
            && connection.Session.State == SessionState.CharacterSelected
            && Cn115TitleSync.IsCurrentSelection(connection, account, character, selection)
            && connection.Session.SelectionRevision == revision && ReferenceEquals(connection.LiveCn115KeyMaterial, keys);
        void EnsureCurrent()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new OperationCanceledException("Replay favorite selection changed");
        }
        if (!Current()) return;
        using var projection = connection.GuardRequestProjection(keys, Current);
        byte[] response;
        if (OpCode == 841)
        {
            if (frame.Length != 13) return;
            var rows = store.Read(account, character);
            if (!Current()) return;
            response = ReplayFavoriteCn115.ListSuccess(Array.ConvertAll(rows,
                row => new ReplayFavoriteCn115.Entry(row.Server, row.Name)));
            log.Write(ProtocolLogLevel.Info, "REPLAY_FAVORITE", $"C841 list character={character} count={rows.Length}", connection.ConnectionId);
        }
        else
        {
            ReplayFavoriteCn115.Request request;
            try
            {
                if (frame.Length <= 13) throw new InvalidDataException("C840 missing body");
                request = ReplayFavoriteCn115.ParseRequest(Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false));
                if (request.Operation > 1 || request.FirstText.Length > 4096 || request.SecondText.Length is < 1 or > 255
                    || Array.IndexOf(request.SecondText, (byte)0) >= 0)
                    throw new InvalidDataException("C840 unsupported operation or favorite name");
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException)
            {
                log.Write(ProtocolLogLevel.Warn, "REPLAY_FAVORITE", $"C840 rejected malformed {e.Message}", connection.ConnectionId);
                return;
            }
            var result = Cn115GuildConnectionLifetime.Commit(connection, connection,
                () => store.Change(account, character, request.Operation, request.Server,
                    request.FirstText, request.SecondText, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), EnsureCurrent));
            if (!Current()) return;
            response = result is ReplayFavoriteStatus.Applied or ReplayFavoriteStatus.Unchanged
                ? ReplayFavoriteCn115.ChangeSuccess(request.Operation) : ReplayFavoriteCn115.Failure();
            log.Write(ProtocolLogLevel.Info, "REPLAY_FAVORITE", $"C840 character={character} operation={request.Operation} server={request.Server} result={result}", connection.ConnectionId);
        }
        if (!Current()) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode,
            Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 replay favorites", ct).ConfigureAwait(false);
    }
}