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

public sealed class Cn115MichaelaEquipmentUpgradeHandler(
    ICharacterStore characters,
    Cn115MichaelaEquipmentUpgrade service,
    Cn115Inventory inventory,
    IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;

    public ushort OpCode => 2473;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (frame.Length != 29 || connection.Session.State != SessionState.CharacterSelected)
        {
            return;
        }
        long? accountId = connection.Session.AccountId;
        if (!accountId.HasValue)
        {
            return;
        }
        long account = accountId.GetValueOrDefault();
        accountId = connection.Session.SelectedCharacterId;
        if (!accountId.HasValue)
        {
            return;
        }
        long characterId = accountId.GetValueOrDefault();
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            return;
        }
        CharacterRecord? character = characters.Find(account, characterId);
        if (character == null)
        {
            return;
        }
        var identity = connection.Session.ReadIdentity();
        if (identity.Account != character.AccountId || identity.Character != character.Id || !connection.Session.Owns(identity))
        {
            return;
        }
        byte[]? body = null;
        Cn115MichaelaEquipmentUpgrade.Outcome? outcome = null;
        byte[] response;
        try
        {
            if ((connection.SceneEntrySent && !connection.TutorialReturnSent) || connection.QuestAdventure != null || connection.QuestDungeonMenu)
            {
                throw new InvalidDataException("Michaela upgrade requires town");
            }
            body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
            MichaelaEquipmentUpgradeCn115.Request request = MichaelaEquipmentUpgradeCn115.Parse(body);
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            string key = Cn110ArmoryWireReplayR322.Upgrade(account, characterId, sequence, MichaelaEquipmentUpgradeCn115.Identity(request));
            if (!connection.Session.Owns(identity))
            {
                return;
            }
            outcome = service.Upgrade(character, key, request);
            response = outcome.Result.Response;
            log.Write(ProtocolLogLevel.Info, "MICHAELA-UPGRADE", $"Upgraded type={request.Type} target={outcome.Before}->{outcome.After} at {request.Space}/{request.Slot} substitute={request.ItemId} replay={outcome.Result.Replayed}", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is Cn115MichaelaEquipmentUpgrade.MaterialShortage)
        {
            response = MichaelaEquipmentUpgradeCn115.Failure((ushort)((ex is Cn115MichaelaEquipmentUpgrade.MaterialShortage) ? 17 : 19));
            log.Write(ProtocolLogLevel.Warn, "MICHAELA-UPGRADE", "Rejected C2473: " + ex.Message + "; body=" + ((body == null) ? "<undecrypted>" : Convert.ToHexString(body)), connection.ConnectionId);
        }
        byte[] padded = new byte[(response.Length + 7) & -8];
        response.CopyTo(padded, 0);
        if (!connection.Session.Owns(identity))
        {
            return;
        }
        await connection.Sink.SendAsync(
            GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, padded, encrypt: true)),
            "CN115 Michaela upgrade result",
            ct);
        if (outcome == null)
        {
            return;
        }
        if (!connection.Session.Owns(identity))
        {
            return;
        }
        await inventory.SendBagsAsync(connection, character, ct);
        if (!connection.Session.Owns(identity))
        {
            return;
        }
        if (service.BulkPayments?.SelectedStorage(character) is { } vault)
        {
            await vault.SendAsync(connection, character, ct);
        }
        if (outcome.Worn)
        {
            if (!connection.Session.Owns(identity))
            {
                return;
            }
            await inventory.RefreshAsync(connection, character, ct);
            if (connection.Session.Owns(identity)) await inventory.Armory.SendAsync(connection, character, ct);
        }
    }
}
