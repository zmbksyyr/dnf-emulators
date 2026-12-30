using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// C1/op102 uses an owned creature egg at bag7/u16slot. The pinned client's
/// CORE_CMD callback 144F9C1E0 consumes the command result without extra fields;
/// C0/op102 is a separate growth notification and cannot acknowledge this use.
/// </summary>
public sealed class Cn115CreatureGrowthHandler(ICharacterStore characters, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
    private readonly string instance = Guid.NewGuid().ToString("N");

    public byte Category => 1;

    public ushort OpCode => CreatureEggCn115.Command;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || frame.Length != 29 || frame.Span[0] != Category
            || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..]) != OpCode
            || BinaryPrimitives.ReadUInt32LittleEndian(frame.Span[3..]) != frame.Length
            || connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long accountId
            || connection.Session.SelectedCharacterId is not long characterId
            || connection.Cn115KeyMaterial is not { Length: 334 } keys)
            return;
        var selection = Cn115TitleSync.CaptureSelection(connection);
        string? token = connection.Session.Token;
        bool Current() => !ct.IsCancellationRequested
            && Cn115TitleSync.IsCurrentSelection(connection, accountId, characterId, selection)
            && connection.Session.State == SessionState.CharacterSelected
            && ReferenceEquals(connection.LiveCn115KeyMaterial, keys)
            && ReferenceEquals(connection.Session.Token, token);
        if (!Current()) return;
        CharacterRecord? character = characters.Find(accountId, characterId);
        if (character == null || !Current()) return;
        byte[] identity;
        try
        {
            byte[] plain = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), false);
            identity = CreatureEggCn115.ToEggUseIdentity(CreatureEggCn115.Parse(plain));
            if (inventory.Creatures == null) throw new InvalidDataException("Creature egg service is unavailable");
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
        {
            if (!Current()) return;
            using var projection = connection.GuardRequestProjection(keys, Current);
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode,
                Cn115PacketCipher.Transform(keys, OpCode, CreatureEggCn115.Result(CreatureEggCn115.Rejected), true)),
                "CN115 C102 creature egg rejected", ct).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Warn, "CREATURE", "C102 egg not consumed: " + ex.Message, connection.ConnectionId);
            return;
        }
        long sequence = GameDispatcher.ObserveRequestSequence(connection, BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[11..]));
        string operationKey = Cn115Creatures.EggUseKey(instance, connection, character, selection, sequence, OpCode, 125);
        await inventory.Creatures!.HandleEggUseAsync(connection, character, OpCode, identity, operationKey,
            keys, token, selection, log, ct).ConfigureAwait(false);
    }
}
