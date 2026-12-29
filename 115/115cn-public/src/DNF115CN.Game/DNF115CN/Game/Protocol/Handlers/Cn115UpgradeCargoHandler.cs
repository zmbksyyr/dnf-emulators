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
/// Handles C400 (<c>ENUM_CMDPACKET_UPGRADE_CARGO</c>) for personal cargo upgrade tickets
/// (<c>[upgrade cargo]</c>, <c>[upgrade second cargo]</c>, and fixed-tier personal cargo tickets).
/// </summary>
public sealed class Cn115UpgradeCargoHandler(
    ICharacterStore characters,
    Cn115Storage storage,
    Cn115Inventory inventory,
    IProtocolLog log) : IGameMessageHandler
{
    public byte Category => PersonalCargoUpgradeTicketCn115.Category;

    public ushort OpCode => PersonalCargoUpgradeTicketCn115.Command;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || frame.Length is not (21 or 29))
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
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            PersonalCargoUpgradeTicketCn115.Request request = PersonalCargoUpgradeTicketCn115.Parse(identity);
            if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
            {
                throw Cn115Storage.CreatePersonalCargoFailure(
                    PersonalCargoUpgradeTicketCn115.ErrorInvalidState,
                    "Personal cargo upgrade ticket requires town");
            }
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            string key = Cn110NativeUtilityWireReplayR321.Storage(accountId.Value, characterId.Value, OpCode, sequence, identity);
            Cn115Storage.PersonalCargoUpgradeResult result = storage.UpgradePersonalByTicket(character, request, key, identity);
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            await connection.Sink.SendAsync(
                GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, result.Receipt.Response, encrypt: true)),
                "CN115 committed personal cargo upgrade C400",
                ct);
            replied = true;
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            if (result.UpgradedSpace.HasValue)
            {
                await storage.SendPersonalCapacityAsync(connection, character, result.UpgradedSpace.Value, ct);
            }
            else
            {
                await storage.SendPersonalCapacityAsync(connection, character, PvfPersonalCargoUpgradeTicket.FirstSpace, ct);
                if (!connection.Session.Owns(stamp))
                {
                    return;
                }
                await storage.SendPersonalCapacityAsync(connection, character, PvfPersonalCargoUpgradeTicket.SecondSpace, ct);
            }
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            await inventory.SendBagsAsync(connection, character, ct);
            log.Write(
                ProtocolLogLevel.Info,
                "STORAGE",
                $"C400 personal cargo upgraded slot={request.TicketSlot} space={result.UpgradedSpace} capacity={result.PreviousCapacity}->{result.NewCapacity} replay={result.Receipt.Replayed}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            ushort errorCode = Cn115Storage.PersonalCargoFailureCode(ex);
            log.Write(ProtocolLogLevel.Warn, "STORAGE", $"C400 rejected (error=0x{errorCode:x2}): {ex.Message}", connection.ConnectionId);
            if (!replied && connection.Session.Owns(stamp))
            {
                byte[] failure = PersonalCargoUpgradeTicketCn115.Failure(errorCode);
                await connection.Sink.SendAsync(
                    GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, failure, encrypt: true)),
                    $"CN115 rejected personal cargo upgrade C400 error=0x{errorCode:x2}",
                    ct);
            }
        }
    }
}
