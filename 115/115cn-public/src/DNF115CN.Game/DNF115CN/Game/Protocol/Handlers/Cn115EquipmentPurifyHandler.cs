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

public sealed class Cn115EquipmentPurifyHandler(
	ICharacterStore characters,
	Cn115EquipmentPurify service,
	Cn115Inventory inventory,
	IProtocolLog log,
	Cn115BootstrapOptions? options = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => EquipmentPurifyCn115.OpCode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length < 29)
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
		bool committed = false;
		byte[]? identity = null;
		try
		{
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Equipment purify requires town");
			}
			identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string key = Cn110EconomicWireReplayR130.Resolve(character.AccountId, character.Id, "purify:204", seq, identity);
			Cn115EquipmentPurify.Outcome outcome = service.Purify(character, key, identity);
			committed = true;

			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			byte[] encrypted = Cn115PacketCipher.Transform(keys, OpCode, outcome.Use.Response, encrypt: true);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, encrypted), "CN115 equipment purify result", ct);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			await inventory.SendEquipmentEditSlotsAsync(connection, character, stamp, outcome.ScrollAddress, outcome.TargetAddress, ct);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			await inventory.SendBagsAsync(connection, character, ct);
			if (connection.Session.Owns(stamp))
			{
				await inventory.RefreshAsync(connection, character, ct);
			}
			if (!outcome.Use.Replayed)
			{
				log.Write(
					ProtocolLogLevel.Info,
					"PURIFY",
					$"Committed C204 mode={outcome.Mode} target=({outcome.TargetAddress.Space},{outcome.TargetAddress.Slot},{outcome.TargetItem}) scroll=({outcome.ScrollAddress.Space},{outcome.ScrollAddress.Slot},{outcome.ScrollItem}) rem={outcome.ScrollRemainingCount} amp=0x{outcome.PreviousAmplifyType:X2}->{outcome.AmplifyOption}:{outcome.AmplifyValue}",
					connection.ConnectionId);
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or OverflowException or SqliteException)
		{
			if (!committed && connection.Session.Owns(stamp))
			{
				ushort reason = options?.OptionSystemFailureCode ?? EquipmentPurifyCn115.DefaultFailureCode;
				if (reason == 0)
				{
					reason = EquipmentPurifyCn115.DefaultFailureCode;
				}
				byte[] refused = EquipmentPurifyCn115.Failure(reason);
				await connection.Sink.SendAsync(
					GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, refused, encrypt: true)),
					"CN115 equipment purify refused",
					ct);
			}
			log.Write(
				ProtocolLogLevel.Warn,
				"PURIFY",
				$"Rejected op204: {ex.Message}; body={((identity == null) ? "<undecrypted>" : Convert.ToHexString(identity))}",
				connection.ConnectionId);
		}
	}
}
