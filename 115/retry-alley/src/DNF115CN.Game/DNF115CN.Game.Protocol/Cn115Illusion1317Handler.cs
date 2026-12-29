#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Validates and retains the current illusion-window operation request.</summary>
public sealed class Cn115Illusion1317Handler(SqliteIllusion1317Store store, IProtocolLog log, Cn115WindowActivities? windows = null) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1317;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return;

        long revision = connection.Session.SelectionRevision;
        bool Selected() => connection.Session.State == SessionState.CharacterSelected
            && connection.Session.SelectionRevision == revision
            && connection.Session.AccountId == account && connection.Session.SelectedCharacterId == character;
        void CheckOwner()
        {
            ct.ThrowIfCancellationRequested();
            if (connection.Session.State != SessionState.CharacterSelected || connection.Session.SelectionRevision != revision
                || connection.Session.AccountId != account || connection.Session.SelectedCharacterId != character)
                throw new OperationCanceledException("Window selection changed");
        }
        try
        {
            byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span);
            ValidateRequest(body);
            int count = store.Record(account, character, body.AsSpan(0, 15),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), EnsureCurrentSelection);
            // Only stage or reconcile here; personal confirmation owns any economic operation.
            var outcome = windows?.OpenQuiz(account, character, CheckOwner);
            if (outcome != null)
                await Cn115WindowPolicyReply.SendAsync(connection, outcome, Selected, ct).ConfigureAwait(false);
            if (!Selected()) return;
            connection.Session.Touch();
            log.Write(ProtocolLogLevel.Info, "ILLUSION",
                $"C1317 consumed character={character} opaque={body[0]} received={count}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "ILLUSION", $"C1317 rejected: {ex.Message}", connection.ConnectionId);
        }
        return;

        void EnsureCurrentSelection()
        {
            ct.ThrowIfCancellationRequested();
            if (connection.Session.State != SessionState.CharacterSelected
                || connection.Session.SelectionRevision != revision
                || connection.Session.AccountId != account
                || connection.Session.SelectedCharacterId != character)
                throw new OperationCanceledException("C1317 selected owner changed before persistence");
        }
    }

    public static void ValidateRequest(ReadOnlySpan<byte> body)
    {
        if ((body.Length != 15 && body.Length != 16) || body[15..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1317 requires fifteen bytes with canonical zero padding");
        // Current native sender leaves byte0 uninitialized, then writes an
        // eight-byte1 and six zero bytes. Retain byte0 without interpreting it.
        if (body[1] != 1 || body[2..15].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1317 unsupported operation or reserved fields");
    }
}
