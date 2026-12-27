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
        var r44Identity = connection.Session.ReadIdentity();
        if (r44Identity.Account != character.AccountId || r44Identity.Character != character.Id ||
            !connection.Session.Owns(r44Identity)) return;
		byte[] identity = Cn115PacketCipher.Transform(keys, OpCode, frame.Span.Slice(13), encrypt: false);
		ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
        string key = Cn110EquipmentConfigWireReplayR142.StarEmblemKey(valueOrDefault, valueOrDefault2, sequence, identity);
		Cn115StarEmblems.Result result;
		try
		{
			if (connection.QuestAdventure != null || connection.QuestDungeonMenu || (connection.SceneEntrySent && !connection.TutorialReturnSent))
			{
				throw new InvalidDataException("Star emblem exchange requires town");
			}
			inventory.BuildAppearance(connection, character);
            if (!connection.Session.Owns(r44Identity)) return;
			result = stars.Apply(character, key, identity);
		}
		catch (Exception ex) when ((ex is InvalidDataException || ex is ArgumentException || ex is OverflowException || ex is SqliteException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "STAR", "Not applied: " + ex.Message, connection.ConnectionId);
            if (!connection.Session.Owns(r44Identity)) return;
			await inventory.SendBagsAsync(connection, character, ct);
			if (connection.Session.Owns(r44Identity))
			{
				await inventory.RefreshAsync(connection, character, ct);
				if (connection.Session.Owns(r44Identity))
				{
					byte[] failure = StarEmblemCn115.Failure(19, Convert.FromHexString(options.StarEmblemTrailerHex));
					await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 2407, Cn115PacketCipher.Transform(keys, 2407, failure, encrypt: true)), "CN115 star emblem rejected", ct);
				}
			}
			return;
		}
		bool sentFullBags = false;
		if (result.ChangedCores.Length != 0)
		{
			if (result.ChangedCores.Length > 255)
			{
				if (!connection.Session.Owns(r44Identity)) return;
				await inventory.SendBagsAsync(connection, character, ct);
				sentFullBags = true;
			}
			else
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
				if (!connection.Session.Owns(r44Identity)) return;
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 1669, Cn115PacketCipher.Transform(keys, 1669, array3, encrypt: true), compressed: true), "CN115 star emblem bag delta", ct);
			}
		}
		if (result.Replayed && !sentFullBags)
		{
            if (!connection.Session.Owns(r44Identity)) return;
			await inventory.SendBagsAsync(connection, character, ct);
		}
        if (!connection.Session.Owns(r44Identity)) return;
		await inventory.RefreshAsync(connection, character, ct);
        if (!connection.Session.Owns(r44Identity)) return;
		await connection.Sink.SendAsync(GamePacketCn115.Seal(1, 2407, Cn115PacketCipher.Transform(keys, 2407, result.Response, encrypt: true)), "CN115 star emblem result", ct);
		log.Write(ProtocolLogLevel.Info, "STAR", $"Saved star exchange; replay={result.Replayed}; changedSlots={result.ChangedCores.Length}", connection.ConnectionId);
	}
}
