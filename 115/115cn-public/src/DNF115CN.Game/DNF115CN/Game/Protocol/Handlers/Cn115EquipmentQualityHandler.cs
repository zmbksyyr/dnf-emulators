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

public sealed class Cn115EquipmentQualityHandler(
	ICharacterStore characters,
	Cn115EquipmentQuality service,
	Cn115Inventory inventory,
	IProtocolLog log,
	Cn115Storage? storage = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => EquipmentQualityCn115.OpCode;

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
				throw new EquipmentQualityException(EquipmentQualityCn115.ErrorGeneral, "Equipment quality adjustment requires town");
			}
			identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string key = Cn110EconomicWireReplayR130.Resolve(character.AccountId, character.Id, "kaleido:81", seq, identity);
			Cn115EquipmentQuality.Outcome outcome = service.Reset(character, key, identity, new byte[5]);
			committed = true;

			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			// Deliver N14 target slot update BEFORE S81 so client reads the updated quality seed when KaleidoBoxWindow refreshes.
			ItemAddress[] editSlots = outcome.ConsumedBagAddress.HasValue
				? [outcome.TargetAddress, outcome.ConsumedBagAddress.Value]
				: [outcome.TargetAddress];
			await inventory.SendEquipmentEditSlotsAsync(connection, character, stamp, editSlots, ct);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			byte[] encrypted = Cn115PacketCipher.Transform(keys, OpCode, outcome.Use.Response, encrypt: true);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, encrypted), "CN115 quality reset result", ct);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			await inventory.SendBagsAsync(connection, character, ct);
			if (outcome.UsedVault && storage != null && connection.Session.Owns(stamp))
			{
				await storage.SendAsync(connection, character, ct);
			}
			if (connection.Session.Owns(stamp))
			{
				await inventory.RefreshAsync(connection, character, ct);
			}
			if (!outcome.Use.Replayed)
			{
				log.Write(ProtocolLogLevel.Info, "KALEIDO", $"Committed C81 target=({outcome.TargetAddress.Space},{outcome.TargetAddress.Slot}) box={outcome.BoxItem} vault={outcome.UsedVault} quality={EquipmentQualityCn115.QualityPercent(outcome.OldSeed)}%->{EquipmentQualityCn115.QualityPercent(outcome.NewSeed)}%", connection.ConnectionId);
			}
		}
		catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or ArgumentException or OverflowException or SqliteException)
		{
			if (!committed && connection.Session.Owns(stamp))
			{
				ushort reason = ex is EquipmentQualityException eqEx ? eqEx.Reason : EquipmentQualityCn115.ErrorGeneral;
				byte[] refused = EquipmentQualityCn115.Failure(reason);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, refused, encrypt: true)), "CN115 quality reset refused", ct);
			}
			log.Write(ProtocolLogLevel.Warn, "KALEIDO", $"Rejected op81: {ex.Message}; body={((identity == null) ? "<undecrypted>" : Convert.ToHexString(identity))}", connection.ConnectionId);
		}
	}
}
