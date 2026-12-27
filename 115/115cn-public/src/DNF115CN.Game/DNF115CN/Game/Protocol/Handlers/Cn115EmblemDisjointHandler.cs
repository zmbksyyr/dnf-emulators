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

public sealed class Cn115EmblemDisjointHandler(ICharacterStore characters, Cn115EmblemDisjoint service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 2408;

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
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != characterRecord.AccountId || stamp.Character != characterRecord.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		byte[] response;
		try
		{
			if ((connection.SceneEntrySent && !connection.TutorialReturnSent) || connection.QuestDungeonMenu || connection.QuestAdventure != null)
			{
				throw new InvalidDataException("Emblem disjoint requires town");
			}
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110EquipmentConfigWireReplayR142.EmblemDisjointKey(valueOrDefault, valueOrDefault2, value, identity);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			response = service.Execute(characterRecord, operationKey, identity).Response;
			log.Write(ProtocolLogLevel.Info, "EMBLEM-DISJOINT", "Current PVF rewards; per-unit uniform quantity rule", connection.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "EMBLEM-DISJOINT", "Not applied: " + ex.Message, connection.ConnectionId);
			response = EmblemDisjointCn115.Failure(options.EmblemDisjointFailureCode);
		}
		if (connection.Session.Owns(stamp))
		{
			await inventory.SendBagsAsync(connection, characterRecord, ct);
			if (connection.Session.Owns(stamp))
			{
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 emblem disjoint result", ct);
			}
		}
	}
}
