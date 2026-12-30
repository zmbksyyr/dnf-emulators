using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115StarEmblemHandler(ICharacterStore characters, Cn115Inventory inventory, Cn115StarEmblems stars, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	private readonly string instance = Guid.NewGuid().ToString("N");

	public byte Category => 1;

	public ushort OpCode => 2407;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.Session.State != SessionState.CharacterSelected || frame.Length != 45)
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
		if ((object)character == null || character.Level > options.SupportedTownMaximumLevel)
		{
			return;
		}
		byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
		string key = $"star:{instance}:{connection.ConnectionId}:{BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11))}";
		Cn115StarEmblems.Result result;
		try
		{
			inventory.BuildAppearance(connection, character);
			result = stars.Apply(character, key, identity);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "STAR", "Not applied: " + ex.Message, connection.ConnectionId);
			await inventory.SendBagsAsync(connection, character, ct);
			return;
		}
		if (result.ChangedCores.Length != 0)
		{
			byte[] array = StarEmblemCn115.BagDelta(result.ChangedCores, Convert.FromHexString(options.StarEmblemTrailerHex));
			using MemoryStream output = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(array);
			}
			byte[] array2 = output.ToArray();
			byte[] array3 = new byte[(array2.Length + 15) / 16 * 16];
			array2.CopyTo(array3, 0);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 1669, Cn115PacketCipher.Transform(keys, 1669, array3, encrypt: true), compressed: true), "CN115 star emblem bag delta", ct);
		}
		if (result.Replayed)
		{
			await inventory.SendBagsAsync(connection, character, ct);
		}
		await connection.Sink.SendAsync(inventory.BuildAppearance(connection, character), "CN115 saved star emblem state", ct);
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 2407, Cn115PacketCipher.Transform(keys, 2407, result.Response, encrypt: true)), "CN115 star emblem result", ct);
		log.Write(ProtocolLogLevel.Info, "STAR", $"Saved star exchange; replay={result.Replayed}; changedSlots={result.ChangedCores.Length}", connection.ConnectionId);
	}
}
