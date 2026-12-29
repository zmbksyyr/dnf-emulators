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

public sealed class Cn115KnightShieldsHandler(ICharacterStore characters, Cn115KnightShields shields, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 649;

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
		if ((object)character != null)
		{
			byte[] response;
			try
			{
				if (frame.Span[0] != Category || BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1)) != OpCode || BinaryPrimitives.ReadUInt32LittleEndian(frame.Span.Slice(3)) != frame.Length)
				{
					throw new InvalidDataException("Invalid shield selection frame header");
				}
				byte[] body = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
				response = shields.Favorites(character, $"shield-fav:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}", body).Response;
			}
			catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
			{
				log.Write(ProtocolLogLevel.Warn, "SHIELD", "Favorites rejected: " + ex.Message, connection.ConnectionId);
				await shields.SendAsync(connection, character, ct);
				return;
			}
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, response, encrypt: true)), "CN115 shield favorites result", ct);
			await shields.SendAsync(connection, character, ct);
		}
	}
}
