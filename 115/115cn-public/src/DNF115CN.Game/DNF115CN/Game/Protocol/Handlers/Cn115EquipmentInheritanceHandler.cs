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

public sealed class Cn115EquipmentInheritanceHandler(ICharacterStore characters, Cn115EquipmentInheritance service, Cn115Inventory inventory, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 1722;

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
		CharacterRecord character = characters.Find(valueOrDefault, valueOrDefault2);
		if ((object)character != null)
		{
            var r44Identity = connection.Session.ReadIdentity();
            if (r44Identity.Account != character.AccountId || r44Identity.Character != character.Id ||
                !connection.Session.Owns(r44Identity)) return;
			byte[] response;
			try
			{
				byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
				ushort value = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
                if (!connection.Session.Owns(r44Identity)) return;
				response = service.Use(character, Cn110EconomicWireReplayR131.Inheritance(character.AccountId,character.Id,value,identity), identity).Response;
			}
			catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
			{
				log.Write(ProtocolLogLevel.Warn, "INHERIT", "Not applied: " + ex.Message, connection.ConnectionId);
				response = EquipmentInheritCn115.Failure(options.InheritanceFailureCode);
			}
            if (!connection.Session.Owns(r44Identity)) return;
			await inventory.SendBagsAsync(connection, character, ct);
            if (!connection.Session.Owns(r44Identity)) return;
            if (service.BulkPayments?.SelectedStorage(character) is { } storage) await storage.SendAsync(connection, character, ct);
            if (!connection.Session.Owns(r44Identity)) return;
			await inventory.RefreshAsync(connection, character, ct);
            if (!connection.Session.Owns(r44Identity)) return;
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, response, encrypt: true)), "CN115 equipment inheritance result", ct);
		}
	}
}
