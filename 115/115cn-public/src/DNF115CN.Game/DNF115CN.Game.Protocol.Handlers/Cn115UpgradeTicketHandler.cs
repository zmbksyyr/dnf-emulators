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
		byte[] array;
		try
		{
			if (connection.QuestAdventure != null || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Upgrade ticket requires town");
			}
			byte[] identity = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			InventoryUseResult inventoryUseResult = service.Use(character, $"ticket:{instance}:{connection.ConnectionId}:{value}", identity);
			array = inventoryUseResult.Response;
			log.Write(ProtocolLogLevel.Info, "ENHANCE", $"Upgrade ticket committed replay={inventoryUseResult.Replayed} sourceSlot={BinaryPrimitives.ReadInt16LittleEndian(array.AsSpan(2))} remaining={BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(4))} method={array[10]} old={array[11]} result={array[12]} new={array[13]}", connection.ConnectionId);
			if (array[12] == 3)
			{
				log.Write(ProtocolLogLevel.Info, "LOCAL-RULE", "Nonofficial destruction compensation formula; an attached ordinary fusion stone returns as its original complete instance.", connection.ConnectionId);
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "ENHANCE", "Upgrade ticket not consumed: " + ex.Message, connection.ConnectionId);
			array = UpgradeTicketCn115.Failure(options.UpgradeTicketFailureCode);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true)), "CN115 upgrade ticket result", ct);
		await inventory.SendBagsAsync(connection, character, ct);
		await inventory.RefreshAsync(connection, character, ct);
	}
}
