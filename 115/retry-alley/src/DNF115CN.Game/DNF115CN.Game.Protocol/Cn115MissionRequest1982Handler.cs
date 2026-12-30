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

/// <summary>Validates and retains the current mission-tree operation request.</summary>
public sealed class Cn115MissionRequest1982Handler(SqliteMissionRequest1982Store store, IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1982;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    /// <summary>Validate the pinned 32-byte encrypted request and its complete transport header.</summary>
    public static bool IsValidRequestFrame(ReadOnlySpan<byte> frame) => frame.Length == 45
        && frame[0] == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(1, 2)) == RequestOpCode
        && BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(3, 4)) == (uint)frame.Length;

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long character)
            return Task.CompletedTask;

        try
        {
            if (!IsValidRequestFrame(frame.Span))
                throw new InvalidDataException("C1982 requires a canonical forty-five-byte request frame");
            byte[] body = Cn115AvatarFamilyWire.OpenBody(connection, OpCode, frame.Span);
            ValidateRequest(body);
            int count = store.Record(account, character, body.AsSpan(0, 25),
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), EnsureCurrentSelection);
            connection.Session.Touch();
            // [SERVER_POLICY] Retain the exact selected-owner request while the
            // current mission state/reward mapping is being established.
            log.Write(ProtocolLogLevel.Info, "MISSION-REQUEST",
                $"C1982 consumed character={character} key={BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(1, 4))} selector={BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(5, 4))} received={count}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "MISSION-REQUEST", $"C1982 rejected: {ex.Message}", connection.ConnectionId);
        }
        return Task.CompletedTask;

        void EnsureCurrentSelection()
        {
            ct.ThrowIfCancellationRequested();
            if (connection.Session.State != SessionState.CharacterSelected
                || connection.Session.AccountId != account
                || connection.Session.SelectedCharacterId != character)
                throw new OperationCanceledException("C1982 selected owner changed before persistence");
        }
    }

    public static void ValidateRequest(ReadOnlySpan<byte> body)
    {
        if ((body.Length != 25 && body.Length != 32) || body[25..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1982 requires twenty-five bytes with canonical zero padding");
        int key = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1, 4));
        // [SERVER_POLICY] Current native callers establish keys1 through7.
        // Other fields remain opaque until mission ownership is established.
        if (key is < 1 or > 7)
            throw new InvalidDataException("C1982 unsupported mission-tree key");
    }
}
