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
/// Handles C422 (<c>ENUM_CMDPACKET_UPGRADE_INVENTORY</c>) for inventory expansion tickets
/// (<c>[upgrade inventory]</c> and legacy inventory expansion tickets).
/// </summary>
public sealed class Cn115UpgradeInventoryHandler(
    ICharacterStore characters,
    Cn115InventoryUpgrade upgrade,
    Cn115Inventory inventory,
    IProtocolLog log) : IGameMessageHandler
{
    public byte Category => InventoryUpgradeCn115.Category;

    public ushort OpCode => InventoryUpgradeCn115.Command;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 13 + InventoryUpgradeCn115.WireBlockLength)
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
            InventoryUpgradeCn115.Request request = InventoryUpgradeCn115.Parse(identity);
            if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
            {
                throw Cn115InventoryUpgrade.CreateFailure(
                    InventoryUpgradeCn115.ErrorInvalidState,
                    "Inventory upgrade ticket requires town");
            }
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            string key = Cn110EconomicWireReplayR130.Resolve(
                accountId.Value,
                characterId.Value,
                "inventory-upgrade",
                sequence,
                identity);
            Cn115InventoryUpgrade.Result result = upgrade.Upgrade(character, request, key, identity);
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            await connection.Sink.SendAsync(
                GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, result.Receipt.Response, encrypt: true)),
                "CN115 committed inventory upgrade C422",
                ct);
            replied = true;
            if (!connection.Session.Owns(stamp))
            {
                return;
            }
            if (result.Receipt.Response.Length > 0 && result.Receipt.Response[0] == 1)
            {
                if (result.NewExpansion is 8 or 16 or 24)
                {
                    await upgrade.SendExpansionAsync(connection, character, ct);
                    if (!connection.Session.Owns(stamp))
                    {
                        return;
                    }
                }
                await inventory.SendBagsAsync(connection, character, ct);
            }
            log.Write(
                ProtocolLogLevel.Info,
                "INVENTORY",
                $"C422 inventory upgraded slot={request.TicketSlot} expansion={result.PreviousExpansion}->{result.NewExpansion} replay={result.Receipt.Replayed}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or OverflowException or SqliteException)
        {
            ushort errorCode = Cn115InventoryUpgrade.FailureCode(ex);
            log.Write(ProtocolLogLevel.Warn, "INVENTORY", $"C422 rejected (error=0x{errorCode:x2}): {ex.Message}", connection.ConnectionId);
            if (!replied && connection.Session.Owns(stamp))
            {
                byte[] failure = InventoryUpgradeCn115.Failure(errorCode);
                await connection.Sink.SendAsync(
                    GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, failure, encrypt: true)),
                    $"CN115 rejected inventory upgrade C422 error=0x{errorCode:x2}",
                    ct);
            }
        }
    }
}
