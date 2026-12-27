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

public sealed class Cn115AvatarDisjointHandler(ICharacterStore characters, Cn115AvatarDisjoint service, Cn115Inventory inventory, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 202;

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
		byte[] array;
		try
		{
			if ((connection.SceneEntrySent && !connection.TutorialReturnSent) || connection.QuestDungeonMenu || connection.QuestAdventure != null)
			{
				throw new InvalidDataException("Avatar disjoint requires town");
			}
			byte[] identity = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110EquipmentUtilityWireReplayR360.AvatarDisjoint(valueOrDefault, valueOrDefault2, value, identity);
			if (!connection.Session.Owns(stamp))
			{
				return;
			}
			array = service.Execute(character, operationKey, identity).Response;
			log.Write(ProtocolLogLevel.Info, "AVATAR-DISJOINT", "Current CN PVF grade weights and counts; nonofficial local uniform pool rule", connection.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "AVATAR-DISJOINT", "Not applied: " + ex.Message, connection.ConnectionId);
			array = AvatarDisjointCn115.Failure(23);
		}
		if (connection.Session.Owns(stamp))
		{
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, array, encrypt: true)), "CN115 avatar disjoint result", ct);
			if (connection.Session.Owns(stamp))
			{
				await inventory.SendBagsAsync(connection, character, ct);
			}
		}
	}
}
