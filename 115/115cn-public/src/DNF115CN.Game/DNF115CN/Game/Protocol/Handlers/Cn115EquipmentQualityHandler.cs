using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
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
			if (Cn115SoleEquipment.IsSoleResealRequest(identity, out _, out _))
			{
				var inventory = service.Inventory ?? throw new InvalidOperationException("Missing inventory");
				var sole = inventory.SoleEquipmentService ?? throw new InvalidOperationException("Missing sole equipment service");
				string resealKey = Cn110EconomicWireReplayR130.Resolve(character.AccountId, character.Id, "sole-reseal:81", seq, identity);
				var reseal = sole.TryReseal(character, resealKey, identity);
				committed = true;
				if (!connection.Session.Owns(stamp)) return;
				await inventory.SendEquipmentEditSlotsAsync(connection, character, stamp, [reseal.TargetAddress], ct);
				if (!connection.Session.Owns(stamp)) return;
				byte[] reply = Cn115PacketCipher.Transform(keys, OpCode, reseal.Use.Response, encrypt: true);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, reply), "CN115 sole reseal result", ct);
				if (!connection.Session.Owns(stamp)) return;
				await inventory.SendBagsAsync(connection, character, ct);
				if (reseal.UsedVault && storage != null && connection.Session.Owns(stamp))
					await storage.SendAsync(connection, character, ct);
				if (!connection.Session.Owns(stamp)) return;
				await inventory.RefreshAsync(connection, character, ct);
				return;
			}
			string key = Cn110EconomicWireReplayR130.Resolve(character.AccountId, character.Id, "kaleido:81", seq, identity);
			Cn115EquipmentQuality.Outcome outcome = service.Reset(character, key, identity);
			committed = true;

			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			// Native order verified on the live 56.0.21 client: S2C 81 receipt (9 bytes) first,
			// then only the box row and target row as single-row N14 updates. Full bag snapshots
			// and equipment stat refreshes would close KaleidoBoxWindow before the animation plays.
			byte[] encrypted = Cn115PacketCipher.Transform(keys, OpCode, outcome.Use.Response, encrypt: true);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, encrypted), "CN115 quality reset result", ct);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}

			if (outcome.UsedVault)
			{
				if (storage != null)
				{
					await storage.SendAsync(connection, character, ct);
					if (!connection.Session.Owns(stamp))
					{
						return;
					}
				}
				byte[] vaultTarget = BuildRecord(outcome.TargetAddress.Slot, outcome.TargetState);
				await SendRowListAsync(connection, keys, outcome.TargetAddress.Space, [vaultTarget], "CN115 quality reset worn", ct);
			}
			else if (outcome.ConsumedBagAddress.HasValue)
			{
				ItemAddress boxAddress = outcome.ConsumedBagAddress.Value;
				// A spent box's old slot may already contain a different item on replay.
				byte[] boxRecord = outcome.BoxState is not { Length: 212 }
					? new byte[212]
					: outcome.BoxState.ToArray();
				BinaryPrimitives.WriteInt16LittleEndian(boxRecord.AsSpan(0), boxAddress.Slot);
				byte[] targetRecord = BuildRecord(outcome.TargetAddress.Slot, outcome.TargetState);
				if (outcome.TargetAddress.Space == 0)
				{
					await SendRowListAsync(connection, keys, 0, [boxRecord, targetRecord], "CN115 quality reset inventory", ct);
				}
				else
				{
					await SendRowListAsync(connection, keys, 0, [boxRecord], "CN115 quality reset box", ct);
					if (!connection.Session.Owns(stamp))
					{
						return;
					}
					await SendRowListAsync(connection, keys, outcome.TargetAddress.Space, [targetRecord], "CN115 quality reset target", ct);
				}
			}
			else
			{
				byte[] targetRecord = BuildRecord(outcome.TargetAddress.Slot, outcome.TargetState);
				await SendRowListAsync(connection, keys, outcome.TargetAddress.Space, [targetRecord], "CN115 quality reset target", ct);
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

	private static byte[] BuildRecord(short slot, byte[] state)
	{
		byte[] record = state.Length == 212 ? state.ToArray() : new byte[212];
		BinaryPrimitives.WriteInt16LittleEndian(record.AsSpan(0), slot);
		return record;
	}

	private static async Task SendRowListAsync(
		GameConnectionState connection,
		byte[] keys,
		byte space,
		byte[][] records,
		string label,
		CancellationToken ct)
	{
		int length = 3 + records.Length * 212;
		byte[] body = new byte[(length + 7) / 8 * 8];
		body[0] = space;
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), checked((ushort)records.Length));
		int offset = 3;
		foreach (byte[] record in records)
		{
			record.CopyTo(body, offset);
			offset += 212;
		}
		byte[] wire = Cn115PacketCipher.Transform(keys, 14, body, encrypt: true);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 14, wire), label, ct);
	}
}
