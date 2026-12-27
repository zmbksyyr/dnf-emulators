#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// Handles C549 (<c>ENUM_CMDPACKET_CARGO_TRANSPORT_ITEM</c>) for <c>[cargo transport stone]</c>
/// (<c>action=62</c>), atomically consuming 1 stone and transferring the target item into Account Cargo (Space 12).
/// </summary>
public sealed class Cn115CargoTransportHandler(
    ICharacterStore characters,
    Cn115Storage storage,
    Cn115Inventory inventory,
    IProtocolLog log) : IGameMessageHandler
{
    public byte Category => CargoTransportCn115.Category;

    public ushort OpCode => CargoTransportCn115.OpCode;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 29)
        {
            return;
        }
        long? accountId = connection.Session.AccountId;
        long? characterId = connection.Session.SelectedCharacterId;
        if (!accountId.HasValue || !characterId.HasValue)
        {
            return;
        }
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            return;
        }
        CharacterRecord? character = characters.Find(accountId.Value, characterId.Value);
        if (character == null)
        {
            return;
        }
        LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
        {
            return;
        }

        bool replied = false;
        try
        {
            byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
            if (identity.Length > CargoTransportCn115.PayloadLength)
            {
                identity.AsSpan(CargoTransportCn115.PayloadLength).Clear();
            }
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            CargoTransportCn115.Request request = CargoTransportCn115.Parse(identity);
            if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
            {
                throw Cn115Storage.CreateCargoTransportFailure(
                    CargoTransportCn115.ErrorInvalidState,
                    "Cargo transport stone requires town");
            }
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            string key = Cn110NativeUtilityWireReplayR321.Storage(accountId.Value, characterId.Value, OpCode, sequence, identity);
            Cn115Storage.CargoTransportResult result = storage.TransportByStone(character, request, key, identity);
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            await connection.Sink.SendAsync(
                GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(keys, OpCode, result.Receipt.Response, encrypt: true)),
                "CN115 committed cargo transport C549",
                ct);
            replied = true;
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            await storage.SendAsync(connection, character, Cn115Storage.AccountCargoSpace, ct);
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            await inventory.SendBagsAsync(connection, character, ct);
            if (request.TargetSpace is 2 or 49 && connection.Session.Owns(stamp))
            {
                await storage.SendAsync(connection, character, request.TargetSpace, ct);
            }
            if (request.TargetSpace == 0
                && request.TargetSlot is >= 3 and <= 8
                && inventory.Rule(request.TargetItemId)?.Type == "[charm]"
                && connection.Session.Owns(stamp))
            {
                await inventory.RefreshAsync(connection, character, ct);
            }
            log.Write(
                ProtocolLogLevel.Info,
                "STORAGE",
                $"C549 cargo transport committed stoneSlot={request.StoneSlot} stone={result.StoneItemId} rule={result.RuleIndex} src={request.TargetSpace}/{request.TargetSlot} item={request.TargetItemId} dst=12/{result.DestinationSlot} remain={result.RemainingStoneCount} replay={result.Receipt.Replayed}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            ushort errorCode = Cn115Storage.CargoTransportFailureCode(ex);
            log.Write(ProtocolLogLevel.Warn, "STORAGE", $"C549 rejected (error={errorCode}): {ex.Message}", connection.ConnectionId);
            if (!replied && connection.Session.Owns(stamp))
            {
                byte[] failure = CargoTransportCn115.Failure(errorCode);
                await connection.Sink.SendAsync(
                    GamePacketCn115.Seal(Category, OpCode, Cn115PacketCipher.Transform(keys, OpCode, failure, encrypt: true)),
                    $"CN115 rejected cargo transport C549 error={errorCode}",
                    ct);
            }
        }
    }
}
