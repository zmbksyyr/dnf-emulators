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

public sealed class Cn115EmblemUpgradeHandler(ICharacterStore characters, Cn115EmblemUpgrade service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 2409;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		byte[] keys = c.Cn115KeyMaterial;
		if (keys == null || keys.Length != 334)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long valueOrDefault = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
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
		LogicalSession.IdentityStamp stamp = c.Session.ReadIdentity();
		if (stamp.Account != characterRecord.AccountId || stamp.Character != characterRecord.Id || !c.Session.Owns(stamp))
		{
			return;
		}
		byte[] response;
		try
		{
			if (frame.Length != 45 || (c.SceneEntrySent && !c.TutorialReturnSent) || c.QuestDungeonMenu || c.QuestAdventure != null)
			{
				throw new InvalidDataException("Emblem upgrade requires town and exact request body");
			}
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			string operationKey = Cn110EquipmentConfigWireReplayR142.EmblemUpgradeKey(valueOrDefault, valueOrDefault2, sequence, identity);
			if (!c.Session.Owns(stamp))
			{
				return;
			}
			response = service.Execute(characterRecord, operationKey, identity).Response;
			log.Write(ProtocolLogLevel.Info, "EMBLEM-UPGRADE", "Current PVF fees/grade weights; canonical output pool and character guarantee rule", c.ConnectionId);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "EMBLEM-UPGRADE", "Not applied: " + ex.Message, c.ConnectionId);
			response = EmblemUpgradeCn115.Failure(options.EmblemUpgradeFailureCode);
		}
		if (c.Session.Owns(stamp))
		{
			await inventory.SendBagsAsync(c, characterRecord, ct);
			if (c.Session.Owns(stamp))
			{
				await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 emblem upgrade result", ct);
			}
		}
	}
}
