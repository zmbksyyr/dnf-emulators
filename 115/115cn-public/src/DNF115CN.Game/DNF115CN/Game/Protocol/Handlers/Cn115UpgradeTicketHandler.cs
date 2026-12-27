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

public sealed class Cn115UpgradeTicketHandler(ICharacterStore characters, Cn115UpgradeTickets service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 80;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null || frame.Length < 37 || (frame.Length - 13) % 4 != 0)
		{
			return;
		}
		var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
        bool destroyed = false;
        bool vaultSource = false;
        byte[] array;
		try
		{
			if (connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Upgrade ticket requires town");
			}
			byte[] identity = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			vaultSource = identity.Length > 8 && Cn115Storage.IsStorage(identity[8]);
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110EquipmentUtilityWireReplayR360.UpgradeTicket(valueOrDefault, valueOrDefault2, value, identity);
			InventoryUseResult inventoryUseResult = service.Use(character, operationKey, identity);
			array = inventoryUseResult.Response;
			log.Write(ProtocolLogLevel.Info, "ENHANCE", $"Upgrade ticket committed replay={inventoryUseResult.Replayed} sourceSlot={BinaryPrimitives.ReadInt16LittleEndian(array.AsSpan(2))} remaining={BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(4))} method={array[10]} old={array[11]} result={array[12]} new={array[13]}", connection.ConnectionId);
			destroyed = !inventoryUseResult.Replayed && array[12] == 3;
            if (array[12] == 3)
			{
				log.Write(ProtocolLogLevel.Info, "LOCAL-RULE", "Nonofficial destruction compensation formula; an attached ordinary fusion stone returns as its original complete instance.", connection.ConnectionId);
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "ENHANCE", "Upgrade ticket not consumed: " + ex.Message, connection.ConnectionId);
			array = UpgradeTicketCn115.Failure(options.UpgradeTicketFailureCode);
		}
		if (!connection.Session.Owns(stamp)) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true)), "CN115 upgrade ticket result", ct);
		if (destroyed && connection.Session.Owns(stamp))
            await connection.Sink.SendAsync(Cn110EquipmentWave2.DestructionNotice(cn115KeyMaterial), "CN115 equipment destroyed", ct);
        if (!connection.Session.Owns(stamp)) return;
        var slots = Cn110EquipmentEditWire.UpgradeSlots(array, vaultSource);
        if (slots == null)
            await inventory.SendBagsAsync(connection, character, ct);
        else
            await inventory.SendEquipmentEditSlotsAsync(connection, character, stamp, slots, ct);
        if (connection.Session.Owns(stamp))
            await inventory.RefreshAsync(connection, character, ct);
        if (vaultSource && array.Length > 0 && array[0] == 1 && connection.Session.Owns(stamp) && inventory.EquipmentVault?.Storage is { } storage)
            await storage.SendAsync(connection, character, ct);
        if (destroyed && connection.Session.Owns(stamp))
            await inventory.Armory.SendAsync(connection, character, ct);
	}
}
