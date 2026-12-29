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

public sealed class Cn115OathSelectionHandler(ICharacterStore characters, Cn115OathSelection service, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 2382;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 13)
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
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault2 = accountId.GetValueOrDefault();
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character == null)
		{
			return;
		}
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		// 2382 is also emitted during ordinary equipment refresh by this client.
		// If no oath is actually equipped, reporting a failed oath transaction
		// makes the client display a misleading slot-index error notice.
		if (!service.HasEquippedOath(character))
		{
			log.Write(ProtocolLogLevel.Info, "OATH-SELECTION", "Ignored unsolicited 2382 without equipped oath", connection.ConnectionId);
			return;
		}
		bool accepted = false;
		byte[] array;
		try
		{
			if ((connection.SceneEntrySent && !connection.TutorialReturnSent) || connection.QuestDungeonMenu || connection.QuestAdventure != null)
			{
				throw new InvalidDataException("Oath selection requires town");
			}
			byte[] identity = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			OathSelectionCn115.Request request = OathSelectionCn115.Parse(identity);
			if (!service.OwnsOathRequest(character, request.Item))
			{
				log.Write(ProtocolLogLevel.Info, "OATH-SELECTION", $"Ignored non-oath 2382 item={request.Item} choice={request.Choice}", connection.ConnectionId);
				return;
			}
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110ServiceDurableWireReplayR420.Oath(valueOrDefault, valueOrDefault2, value, identity);
			array = service.Select(character, operationKey, identity).Response;
			accepted = true;
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "OATH-SELECTION", "Not applied: " + ex.Message, connection.ConnectionId);
			array = OathSelectionCn115.Result(success: false, options.OathSelectionFailureCode);
		}
		if (connection.Session.Owns(stamp))
		{
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true)), "CN115 oath selection result", ct);
			if (accepted && connection.Session.Owns(stamp))
			{
				await service.SendAsync(connection, character, ct, force: true);
			}
		}
	}
}
