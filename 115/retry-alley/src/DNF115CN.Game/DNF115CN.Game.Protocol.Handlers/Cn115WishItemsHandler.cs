using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Framing;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115WishItemsHandler(SqliteWishStore store, PvfContentStore items, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1346;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (c.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = c.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = c.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long character = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = c.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334 || frame.Length < 13)
		{
			return;
		}
		GameHeaderC2S gameHeaderC2S = GameHeaderC2S.Parse(frame.Span);
		if (gameHeaderC2S.Category != Category || gameHeaderC2S.OpCode != OpCode || gameHeaderC2S.Length != frame.Length)
		{
			return;
		}
		bool saved = false;
		byte? kind = null;
		int count = 0;
		try
		{
			int length = frame.Length;
			if ((length != 29 && length != 45) || 1 == 0)
			{
				throw new InvalidDataException("Invalid wish request block length");
			}
			WishItemsCn115.Request request = WishItemsCn115.Parse(Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false));
			kind = request.Kind;
			count = request.Items.Length;
			if (request.Items.Any(delegate(uint id)
			{
				if (id != 0)
				{
					PvfContentRecord pvfContentRecord = items.FindEquipment(id);
					if ((object)pvfContentRecord != null)
					{
						return PvfNpcShopCatalog.Scalar(pvfContentRecord, "[rarity]") != 4;
					}
					return true;
				}
				return false;
			}))
			{
				throw new InvalidDataException("Wish items must be registered epic equipment");
			}
			saved = store.Save(account, character, request.Kind, request.Items);
		}
		catch (Exception ex) when (((ex is InvalidDataException || ex is ArgumentException || ex is SqliteException) ? 1 : 0) != 0)
		{
			log.Write(ProtocolLogLevel.Warn, "WISH", "C1346 rejected: " + ex.Message, c.ConnectionId);
		}
		await Send(c, 1, 1346, WishItemsCn115.Saved(saved), ct);
		await RestoreAsync(c, account, character, ct);
		log.Write(saved ? ProtocolLogLevel.Info : ProtocolLogLevel.Warn, "WISH", $"C1346 kind={kind} slots={count} saved={saved}", c.ConnectionId);
	}

	public Task RestoreAsync(GameConnectionState c, long account, long character, CancellationToken ct)
	{
		uint[][] array = store.Read(account, character);
		return Send(c, 0, 1280, WishItemsCn115.Snapshot(array[0], array[1]), ct);
	}

	private static Task Send(GameConnectionState c, byte category, ushort opcode, byte[] body, CancellationToken ct)
	{
		return c.Sink.SendAsync(GamePacketCn115.Seal(category, opcode, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, opcode, SkillLearningCn115.Pad(body, (opcode == 1346) ? 16 : 8), encrypt: true)), "CN115 epic wish save/snapshot", ct);
	}
}
