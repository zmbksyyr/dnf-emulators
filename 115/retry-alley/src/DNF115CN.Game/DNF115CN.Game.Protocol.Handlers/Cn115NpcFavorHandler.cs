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

public sealed class Cn115NpcFavorHandler(ICharacterStore characters, Cn115NpcFavor service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 806;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13)
		{
			return;
		}
		byte[] keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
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
		CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)characterRecord == null)
		{
			return;
		}
		byte[] response;
		bool applied = false;
		try
		{
			if (connection.QuestAdventure != null)
			{
				throw new InvalidDataException("NPC favor requires town");
			}
			byte[] array = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			NpcFavorCn115.Request request = NpcFavorCn115.Parse(array);
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			InventoryUseResult inventoryUseResult = service.Execute(characterRecord, $"favor:{instance}:{connection.ConnectionId}:{value}", array);
			response = inventoryUseResult.Response;
			applied = true;
			log.Write(ProtocolLogLevel.Info, "NPC-FAVOR", $"NPC={request.Npc} operation={request.Operation} replay={inventoryUseResult.Replayed}; " + "PVF costs/thresholds; nonofficial local uniform point roll, CN-midnight quota reset, final-threshold dye unlock", connection.ConnectionId);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "NPC-FAVOR", "Not applied: " + ex.Message, connection.ConnectionId);
			response = NpcFavorCn115.Failure(options.NpcFavorFailureCode);
		}
		await inventory.SendBagsAsync(connection, characterRecord, ct);
		if (applied)
		{
			// The operation reply is not the persisted favor projection.  Refresh the
			// existing 733 snapshot after every applied/replayed mutation so the client
			// does not retain the pre-gift point/palette until the next login.
			await service.SendAsync(connection, characterRecord, ct);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 NPC favor operation result", ct);
	}
}
