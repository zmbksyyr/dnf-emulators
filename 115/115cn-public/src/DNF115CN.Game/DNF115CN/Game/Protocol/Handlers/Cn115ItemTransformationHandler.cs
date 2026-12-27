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

public sealed class Cn115ItemTransformationHandler(
	ICharacterStore characters,
	Cn115ItemTransformation service,
	Cn115Inventory inventory,
	IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => ItemTransformationCn115.OpCode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected)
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

		byte[] response;
		bool succeeded = false;
		bool requiresRefresh = false;
		try
		{
			if (frame.Length != 29)
			{
				throw new InvalidDataException($"Invalid C874 item-transformation frame length {frame.Length}");
			}
			if (connection.QuestAdventure != null
				|| connection.QuestDungeonMenu
				|| (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Item transformation requires town");
			}
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			if (identity.Length > 10)
			{
				identity.AsSpan(10).Clear();
			}
			ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110EconomicWireReplayR130.Resolve(
				accountId.Value,
				characterId.Value,
				"item-transform:874",
				sequence,
				identity);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			Cn115ItemTransformation.Outcome outcome = service.Transform(character, operationKey, identity);
			response = outcome.Use.Response;
			succeeded = response.Length > 0 && response[0] == 1;
			requiresRefresh = outcome.RequiresRefresh;
			if (!outcome.Use.Replayed)
			{
				log.Write(
					ProtocolLogLevel.Info,
					"ITEM-TRANSFORM",
					$"Committed C874 ticket={outcome.TicketItemId} target=({outcome.TargetAddress.Space},{outcome.TargetAddress.Slot},{outcome.TargetItemId}) -> output={outcome.OutputItemId}x{outcome.OutputCount} bonus={outcome.BonusItemId} inPlace={outcome.InPlace}",
					connection.ConnectionId);
			}
		}
		catch (Cn115ItemTransformation.FailureException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM-TRANSFORM", "Rejected C874: " + ex.Message, connection.ConnectionId);
			response = ItemTransformationCn115.Failure(ex.ErrorCode);
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or OverflowException or SqliteException)
		{
			log.Write(ProtocolLogLevel.Warn, "ITEM-TRANSFORM", "Rejected C874: " + ex.Message, connection.ConnectionId);
			response = ItemTransformationCn115.Failure(ItemTransformationCn115.FailureGeneric);
		}

		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await connection.Sink.SendAsync(
			GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)),
			"CN115 item transformation result",
			ct);
		if (succeeded && connection.Session.Owns(stamp))
		{
			await inventory.SendBagsAsync(connection, character, ct);
			if (requiresRefresh && connection.Session.Owns(stamp))
			{
				await inventory.RefreshAsync(connection, character, ct);
			}
		}
	}
}
