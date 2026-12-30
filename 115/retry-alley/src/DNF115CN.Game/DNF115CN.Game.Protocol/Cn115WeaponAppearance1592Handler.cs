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

/// <summary>Validates and retains the current weapon-appearance operation request.</summary>
public sealed class Cn115WeaponAppearance1592Handler(SqliteWeaponAppearance1592Store store, IProtocolLog log, Cn115WindowActivities? windows = null) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1592;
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
            int count = store.Record(account, character, body.AsSpan(0, 8),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), EnsureCurrentSelection);
            // Only stage or reconcile here; personal confirmation owns any economic operation.
            var outcome = windows?.Inspect(account, character, CheckOwner, checked((int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1, 4))), BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6, 2)));
            if (outcome != null)
                await Cn115WindowPolicyReply.SendAsync(connection, outcome, Selected, ct).ConfigureAwait(false);
            if (!Selected()) return;
            connection.Session.Touch();
            log.Write(ProtocolLogLevel.Info, "WEAPON-APPEARANCE",
                $"C1592 consumed character={character} mode={BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1, 4))} slot={BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(6, 2))} received={count}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "WEAPON-APPEARANCE", $"C1592 rejected: {ex.Message}", connection.ConnectionId);
        }
        return;

        void EnsureCurrentSelection()
        {
            ct.ThrowIfCancellationRequested();
            if (connection.Session.State != SessionState.CharacterSelected
                || connection.Session.SelectionRevision != revision
                || connection.Session.AccountId != account
                || connection.Session.SelectedCharacterId != character)
                throw new OperationCanceledException("C1592 selected owner changed before persistence");
        }
    }

    public static void ValidateRequest(ReadOnlySpan<byte> body)
    {
        if ((body.Length != 8 && body.Length != 16) || body[8..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1592 requires eight bytes with canonical zero padding");
        uint mode = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4));
        if (body[0] != 4 || mode is not (1 or 2) || body[5] != 0)
            throw new InvalidDataException("C1592 unsupported operation, mode or reserved field");
    }
}
