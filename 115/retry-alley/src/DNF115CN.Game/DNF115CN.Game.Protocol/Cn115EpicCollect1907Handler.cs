#nullable enable
using System;
using System.IO;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Consumes the two nine-byte C1907 requests emitted by the current epic-event UI.</summary>
public sealed class Cn115EpicCollect1907Handler(SqliteEpicCollect1907Store store, IProtocolLog log, Cn115WindowActivities? windows = null) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1907;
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
        void CheckOwner()
        {
            ct.ThrowIfCancellationRequested();
            if (connection.Session.State != SessionState.CharacterSelected || connection.Session.SelectionRevision != revision
                || connection.Session.AccountId != account || connection.Session.SelectedCharacterId != character)
                throw new OperationCanceledException("Window selection changed");
        }
        try
        {
            if (!IsValidRequestFrame(frame.Span))
                throw new InvalidDataException("C1907 invalid complete request frame");
            byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span);
            ValidateRequest(body);
            CheckOwner();
            int count = store.Record(account, character, body.AsSpan(0, 9), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            // Only stage or reconcile here; personal confirmation owns any economic operation.
            if (windows is not null)
            {
                // [SERVER_POLICY V5-WINDOW-REPLY-1] Return the actual reconciliation result.
                // Native S0 window rendering remains a separate manual acceptance item.
                var result = windows.Reconcile(account, character, CheckOwner);
                await Cn115WindowPolicyReply.SendAsync(connection, result,
                    () => connection.Session.State == SessionState.CharacterSelected
                        && connection.Session.SelectionRevision == revision
                        && connection.Session.AccountId == account
                        && connection.Session.SelectedCharacterId == character, ct).ConfigureAwait(false);
            }
            connection.Session.Touch();
            log.Write(ProtocolLogLevel.Info, "EPIC-COLLECT",
                $"C1907 consumed character={character} mode={BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1, 4))} received={count}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "EPIC-COLLECT", $"C1907 rejected: {ex.Message}", connection.ConnectionId);
        }
    }
    /// <summary>Validate the pinned Twofish request envelope before recording an event receipt.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => frame.Length == 29
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == RequestOpCode
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public static void ValidateRequest(ReadOnlySpan<byte> body)
    {
        if ((body.Length != 9 && body.Length != 16) || body[9..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1907 requires nine bytes with canonical zero padding");
        uint mode = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4));
        if (mode > 1 || (mode == 1 && BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5, 4)) != 0))
            throw new InvalidDataException("C1907 unsupported request shape");
        // Offset zero is unassigned in both traced native senders.
    }

}
