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

public sealed class Cn115CubeContractHandler(ICharacterStore characters, Cn115CubeContract service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 527;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 29)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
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
		long id = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(account, id);
		if ((object)character == null)
		{
			return;
		}
		bool changed = false;
		CubeContractCn115.Request accepted = null;
		byte[] array;
		try
		{
			CubeContractCn115.Request request = CubeContractCn115.Parse(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			QuestAdventureState questAdventure = connection.QuestAdventure;
			if ((questAdventure != null && (!questAdventure.Loaded || questAdventure.Settled)) ? true : false)
			{
				throw new InvalidDataException("Cube selection outside a ready scene");
			}
			byte b = service.Current(account, id);
			string requestKey = Cn110AccountServiceWireReplayR148.CubeContract(account, id, value, request.Opaque, request.Selection);
            InventoryUseResult inventoryUseResult = service.Select(character, request, questAdventure?.RunId ?? "", requestKey);
			array = inventoryUseResult?.Response ?? CubeContractCn115.Failure(options.CubeContractFailureCode);
			changed = (object)inventoryUseResult != null && !inventoryUseResult.Replayed && b != request.Selection;
			if ((object)inventoryUseResult != null)
			{
				accepted = request;
			}
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "CUBE-CONTRACT", "Selection not applied: " + ex.Message, connection.ConnectionId);
			array = CubeContractCn115.Failure(options.CubeContractFailureCode);
		}
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true)), "CN115 cube contract selection result", ct);
		if ((object)accepted != null)
		{
			service.Acknowledged(connection, id, accepted.Selection);
			await service.SendSnapshotAsync(connection, account, id, ct);
		}
		if (changed && connection.QuestAdventure == null)
		{
			await inventory.RefreshAsync(connection, character, ct);
		}
	}
}
