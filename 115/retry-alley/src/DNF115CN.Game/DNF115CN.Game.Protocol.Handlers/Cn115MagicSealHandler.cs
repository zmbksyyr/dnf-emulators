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
		try
		{
			MagicSealCn115.Request request = MagicSealCn115.ParseRequest(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			ushort item = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
			if (!connection.MagicSealRequests.Contains((valueOrDefault2, item)))
			{
				Cn115MagicSeal.Result result = service.Unseal(character, request.Slot);
				connection.MagicSealRequests.Add((valueOrDefault2, item));
				byte[] array = MagicSealCn115.BagUpdate(result.Slot, result.State);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 14, Cn115PacketCipher.Transform(cn115KeyMaterial, 14, array, encrypt: true)), "CN115 magic unseal item update", ct);
				log.Write(ProtocolLogLevel.Info, "MAGIC-UNSEAL-393", $"item={result.Item} instance={result.Instance} slot={result.Slot} cost={result.Cost} replay={result.Replay} manager={request.ManagerState}", connection.ConnectionId);
			}
			await inventory.SendBagsAsync(connection, character, ct);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "MAGIC-UNSEAL-393", "Not applied: " + ex.Message, connection.ConnectionId);
		}
	}
}
