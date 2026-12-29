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

public sealed class Cn115MagicSealHandler(ICharacterStore characters, Cn115MagicSeal service, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 393;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 21)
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
		if ((object)character == null)
		{
			return;
		}
		var stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
		try
		{
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Magic unseal requires town");
			}
			MagicSealCn115.Request request = MagicSealCn115.ParseRequest(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			if (request.Slot < 9) throw new InvalidDataException("Invalid unseal equipment slot");
			ushort item = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			if (!connection.MagicSealRequests.Contains((valueOrDefault2, item)))
			{
				Cn115MagicSeal.Result result = service.Unseal(character, request.Slot);
				if (connection.MagicSealRequests.Count > 256)
				{
					connection.MagicSealRequests.Clear();
				}
				connection.MagicSealRequests.Add((valueOrDefault2, item));
				log.Write(ProtocolLogLevel.Info, "MAGIC-UNSEAL-393", $"item={result.Item} instance={result.Instance} slot={result.Slot} cost={result.Cost} replay={result.Replay} manager={request.ManagerState}", connection.ConnectionId);
			}
			await inventory.SendEquipmentEditSlotsAsync(connection, character, stamp,
                new ItemAddress(0, request.Slot), new ItemAddress(0, 0), ct);
            if (connection.Session.Owns(stamp))
                await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode,
                    Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, Cn110EquipmentEditWire.UnsealCompleted(), true)),
                    "CN115 magic unseal completed", ct);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "MAGIC-UNSEAL-393", "Not applied: " + ex.Message, connection.ConnectionId);
			if (connection.Session.Owns(stamp))
			{
				byte[] refused = { 0, 19, 0, 0, 0, 0, 0, 0 };
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, refused, encrypt: true)), "CN115 magic unseal refused", ct);
			}
		}
	}
}
