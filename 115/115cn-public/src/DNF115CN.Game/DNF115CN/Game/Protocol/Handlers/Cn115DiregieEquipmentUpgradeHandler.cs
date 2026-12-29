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

public sealed class Cn115DiregieEquipmentUpgradeHandler(
    ICharacterStore characters,
    Cn115DiregieEquipmentUpgrade service,
    Cn115Inventory inventory,
    IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;

    public ushort OpCode => 2364;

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
        DiregieEquipmentUpgradeCn115.Request? request = null;
        Cn115DiregieEquipmentUpgrade.Outcome? outcome = null;
        byte[] response;
        try
        {
            body = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
            request = DiregieEquipmentUpgradeCn115.Parse(body);
            ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
            string key = Cn110ArmoryWireReplayR322.Upgrade(account, characterId, sequence, DiregieEquipmentUpgradeCn115.Identity(request));
            if (!connection.Session.Owns(identity))
            {
                return;
            }
            outcome = service.Upgrade(character, key, request);
            response = outcome.Result.Response;
            log.Write(
                ProtocolLogLevel.Info,
                "DIREGIE-UPGRADE",
                $"Upgraded mode={request.Mode} at {request.Space}/{request.Slot} payment={request.Field0} item={outcome.BeforeItem}->{outcome.AfterItem} quality={outcome.Quality} unlockChanged={outcome.UnlockChanged} gold={outcome.GoldAfter} replay={outcome.Result.Replayed}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is Cn115DiregieEquipmentUpgrade.MaterialShortage)
        {
            response = DiregieEquipmentUpgradeCn115.Failure(19);
            string detail = request == null
                ? ""
                : $" mode={request.Mode} at {request.Space}/{request.Slot} payment={request.Field0}";
            log.Write(
                ProtocolLogLevel.Warn,
                "DIREGIE-UPGRADE",
                $"Rejected C2364{detail}: {ex.Message}; body={((body == null) ? "<undecrypted>" : Convert.ToHexString(body))}",
                connection.ConnectionId);
        }
        if (!connection.Session.Owns(identity))
        {
            return;
        }
        if (outcome != null)
        {
            byte[] itemUpdate = CustomOptionCubeCn115.Update(outcome.Space, outcome.Slot, outcome.NextState);
            await connection.Sink.SendAsync(
                GamePacketCn115.Seal(0, 14, Cn115PacketCipher.Transform(keys, 14, itemUpdate, encrypt: true)),
                "CN115 Diregie equipment update",
                ct);
            if (!connection.Session.Owns(identity))
            {
                return;
            }
            byte[] goldState = new byte[212];
            BinaryPrimitives.WriteUInt32LittleEndian(goldState.AsSpan(6), outcome.GoldAfter);
            byte[] goldUpdate = CustomOptionCubeCn115.Update(0, 0, goldState);
            await connection.Sink.SendAsync(
                GamePacketCn115.Seal(0, 14, Cn115PacketCipher.Transform(keys, 14, goldUpdate, encrypt: true)),
                "CN115 Diregie equipment/material update",
                ct);
            if (!connection.Session.Owns(identity))
            {
                return;
            }
        }
        await connection.Sink.SendAsync(
            GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)),
            "CN115 Diregie equipment upgrade result",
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
