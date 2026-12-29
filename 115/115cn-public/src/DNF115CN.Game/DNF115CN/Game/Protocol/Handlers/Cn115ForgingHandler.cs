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

public sealed class Cn115ForgingHandler(ICharacterStore characters, Cn115Forging service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 430;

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
		if ((object)character == null || frame.Length < 29 || (frame.Length - 13) % 4 != 0)
		{
			return;
		}
		var stamp = connection.Session.ReadIdentity();
        if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
        byte[] array;
		try
		{
			if (connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Forging requires town");
			}
			byte[] identity = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			InventoryUseResult inventoryUseResult = service.Use(character, Cn110EconomicWireReplayR131.Forging(character.AccountId,character.Id,value,identity), identity);
			array = inventoryUseResult.Response;
			log.Write(ProtocolLogLevel.Info, "FORGING", $"Committed replay={inventoryUseResult.Replayed} old={array[7]} new={array[9]} result={array[8]}", connection.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "FORGING", "Not consumed: " + ex.Message, connection.ConnectionId);
			array = ForgingCn115.Failure(options.ForgingFailureCode);
		}
		if (!connection.Session.Owns(stamp)) return;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true)), "CN115 forging result", ct);
		if (!connection.Session.Owns(stamp)) return;
        if (array.Length == 16 && array[0] == 1)
        {
            ItemAddress target = new(array[10], BinaryPrimitives.ReadInt16LittleEndian(array.AsSpan(11)));
            ItemAddress material = new(0, BinaryPrimitives.ReadInt16LittleEndian(array.AsSpan(1)));
            await inventory.SendEquipmentEditSlotsAsync(connection, character, stamp, [target, material], ct, forging: true);
        }
        else
            await inventory.SendBagsAsync(connection, character, ct);
        if (connection.Session.Owns(stamp))
            await inventory.RefreshAsync(connection, character, ct);
	}
}
