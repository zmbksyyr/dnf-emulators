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
		byte[] response;
		try
		{
			if (frame.Length != 45 || c.SceneEntrySent || c.QuestAdventure != null)
			{
				throw new InvalidDataException("Emblem upgrade requires town and exact request body");
			}
			byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
			response = service.Execute(characterRecord, $"emblem-upgrade:{instance}:{c.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}", identity).Response;
			log.Write(ProtocolLogLevel.Info, "EMBLEM-UPGRADE", "Current PVF fees/grade weights; nonofficial local uniform pool and character guarantee rule", c.ConnectionId);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "EMBLEM-UPGRADE", "Not applied: " + ex.Message, c.ConnectionId);
			response = EmblemUpgradeCn115.Failure(options.EmblemUpgradeFailureCode);
		}
		await inventory.SendBagsAsync(c, characterRecord, ct);
		await c.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 emblem upgrade result", ct);
	}
}
