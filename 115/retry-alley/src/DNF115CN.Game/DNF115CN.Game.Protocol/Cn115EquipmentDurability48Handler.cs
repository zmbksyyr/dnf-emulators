#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>C1/48 consumes one durability point from the requested worn equipment.</summary>
public sealed class Cn115EquipmentDurability48Handler(
    ICharacterStore characters, SqliteInventoryStore store, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
    // Serialize planning and receipts, including callers outside GameDispatcher.
    private readonly SemaphoreSlim gate = new(1, 1);
    public byte Category => 1;
    public ushort OpCode => 48;

    public static byte ParseSlot(ReadOnlySpan<byte> body)
    {
        if (body.Length != 8 || body[0] is < 12 or > 25 || body[1..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C48 requires one worn slot and seven zero padding bytes");
        return body[0];
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (frame.Length != 21 || frame.Span[0] != Category
            || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]) != OpCode
            || BinaryPrimitives.ReadUInt32LittleEndian(frame.Span[3..]) != frame.Length
            || connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account
            || connection.Session.SelectedCharacterId is not long characterId
            || connection.Cn115KeyMaterial is not { Length: 334 } keys)
            return;

        var selection = Cn115TitleSync.CaptureSelection(connection);
        string? token = connection.Session.Token;
        CancellationToken requestCancellation = ct;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
        ct = lifetime.Token;
        bool Current() => !ct.IsCancellationRequested
            && Cn115TitleSync.IsCurrentSelection(connection, account, characterId, selection)
            && connection.Session.State == SessionState.CharacterSelected
            && ReferenceEquals(connection.LiveCn115KeyMaterial, keys)
            && ReferenceEquals(connection.Session.Token, token);
        void BeforeCommit()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new OperationCanceledException("C48 selection changed");
        }

        try { await gate.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
        {
            return;
        }
        try
        {
            if (!Current()) return;
            CharacterRecord? character = characters.Find(account, characterId);
            if (character == null) return;
            byte slot = ParseSlot(Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], false));
            byte[] identity = [slot];
            long sequence = GameDispatcher.ObserveRequestSequence(connection,
                BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]));
            string operationKey = $"durability48:{connection.ImageCommunicationSession}:{selection.Epoch}:{sequence}";
            InventoryUseResult? result = store.FindUse(account, characterId, operationKey, identity);
            if (result == null)
            {
                InventoryItemRecord item = store.List(account, characterId)
                    .SingleOrDefault(i => i.Address == new ItemAddress(3, slot))
                    ?? throw new InvalidDataException("C48 worn slot is empty");
                int maximum = inventory.Rule(item.Item)?.Durability ?? 0;
                if (item.State.Length != 212 || maximum is <= 0 or > 255)
                    throw new InvalidDataException("C48 equipment has no supported PVF durability");
                ushort before = BinaryPrimitives.ReadUInt16LittleEndian(item.State.AsSpan(11));
                if (before == 0 || before > maximum)
                    throw new InvalidDataException("C48 durability is zero or exceeds the PVF maximum");
                byte[] after = item.State.ToArray();
                BinaryPrimitives.WriteUInt16LittleEndian(after.AsSpan(11), (ushort)(before - 1));
                result = store.EnhanceOnce(account, characterId, operationKey, identity, item, after,
                    Array.Empty<EquipmentMaterialConsumption>(), checked((uint)store.Gold(account, characterId)), 0,
                    Array.Empty<EquipmentSharedConsumption>(), [1, slot], ensureCurrentSelection: BeforeCommit)
                    ?? throw new InvalidDataException("C48 equipment or wallet changed before commit");
            }

            if (!Current()) return;
            using var projection = connection.GuardRequestProjection(keys, Current);
            // [SERVER_POLICY] The native success callback decrements locally. Replays
            // receive the current authoritative equipment snapshot to avoid a second decrement.
            byte[]? packet = result.Replayed
                ? inventory.BuildStats(connection, character, Current)
                : GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, result.Response, true));
            if (packet == null || !Current()) return;
            await connection.Sink.SendAsync(packet, result.Replayed ? "CN115 C48 replay current equipment" : "CN115 C48 durability consumed", ct)
                .ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info, "DURABILITY", $"C48 consumed slot={slot} replay={(result.Replayed ? 1 : 0)}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            // A rejected request has no proven native error enum. Preserve state and send no guessed result.
            log.Write(ProtocolLogLevel.Warn, "DURABILITY", "C48 rejected: " + ex.Message, connection.ConnectionId);
        }
        catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
        {
        }
        finally { gate.Release(); }
    }
}
