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

public sealed class Cn115LimitCubeHandler(
	ICharacterStore characters,
	Cn115LimitCube service,
	Cn115Inventory inventory,
	IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => LimitCubeCn115.OpCode;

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
		long account = accountId.GetValueOrDefault();
		long? characterId = connection.Session.SelectedCharacterId;
		if (!characterId.HasValue)
		{
			return;
		}
		long selectedCharacterId = characterId.GetValueOrDefault();
		byte[]? keys = connection.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		CharacterRecord? character = characters.Find(account, selectedCharacterId);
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
		try
		{
			if (frame.Length != 29)
			{
				throw new InvalidDataException($"Invalid C338 limited-cube frame length {frame.Length}");
			}
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Limited cube requires town");
			}
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			if (identity.Length > 9)
			{
				identity.AsSpan(9).Clear();
			}
			ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110EconomicWireReplayR130.Resolve(account, selectedCharacterId, "limit-cube", sequence, identity);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			Cn115LimitCube.Result result = service.Use(character, operationKey, identity);
			response = result.UseResult.Response;
			succeeded = response.Length > 0 && response[0] == 1;
			log.Write(
				ProtocolLogLevel.Info,
				"LIMIT-CUBE",
				$"Committed cube={result.CubeItemId} input={result.InputItemId} result={result.ResultItemId}x{result.ResultCount} slot={result.ResultSlot} jackpot={result.IsJackpot} bonus={result.BonusItemId}x{result.BonusCount} shared={result.UsedSharedMaterial} replay={result.UseResult.Replayed}",
				connection.ConnectionId);
		}
		catch (Cn115LimitCube.FailureException ex)
		{
			log.Write(ProtocolLogLevel.Warn, "LIMIT-CUBE", "Limited cube not consumed: " + ex.Message, connection.ConnectionId);
			response = LimitCubeCn115.Failure(ex.ErrorCode);
		}
		catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
		{
			log.Write(ProtocolLogLevel.Warn, "LIMIT-CUBE", "Limited cube not consumed: " + ex.Message, connection.ConnectionId);
			response = LimitCubeCn115.Failure(LimitCubeCn115.FailureGeneric);
		}
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await connection.Sink.SendAsync(
			GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)),
			"CN115 limited cube result",
			ct);
		if (succeeded && connection.Session.Owns(stamp))
		{
			await inventory.SendBagsAsync(connection, character, ct);
		}
	}
}
