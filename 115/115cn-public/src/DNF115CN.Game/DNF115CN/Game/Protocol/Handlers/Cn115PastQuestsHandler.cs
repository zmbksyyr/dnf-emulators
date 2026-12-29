using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115PastQuestsHandler(bool prepare, ICharacterStore characters, Cn115Progression progression, Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode
	{
		get
		{
			if (!prepare)
			{
				return 2279;
			}
			return 1422;
		}
	}

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		var stamp = connection.Session.ReadIdentity();
		var preview = connection.PastQuestsPending;
		connection.PastQuestsPending = null;
		bool pastQuestsPending = preview?.Valid(connection.Session, DateTimeOffset.UtcNow) == true;
		if (connection.Session.State != SessionState.CharacterSelected)
		{
			return;
		}
		long? accountId = connection.Session.AccountId;
		if (!accountId.HasValue)
		{
			return;
		}
		long account = accountId.GetValueOrDefault();
		accountId = connection.Session.SelectedCharacterId;
		if (!accountId.HasValue)
		{
			return;
		}
		long id = accountId.GetValueOrDefault();
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		int length = frame.Length;
		byte[] array;
		if (length != 13)
		{
			if (length != 21)
			{
				goto IL_015f;
			}
			array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		}
		else
		{
			if (prepare)
			{
				goto IL_015f;
			}
			array = Array.Empty<byte>();
		}
		goto IL_0162;
		IL_0162:
		byte[] array2 = array;
		bool num = array2 != null && (prepare ? PastQuestsCn115.IsPrepareRequest(array2) : PastQuestsCn115.IsCompleteRequest(array2));
		CharacterRecord character = characters.Find(account, id);
		if (!num || (!prepare && !pastQuestsPending) || progression.Chain == null || !(progression.Store is SqliteCharacterStore sqliteCharacterStore) || (object)character == null || !character.TutorialCompleted || character.Level <= 1 || connection.QuestAdventure != null || connection.QuestDungeonMenu || !connection.QuestTownId.HasValue)
		{
			log.Write(ProtocolLogLevel.Warn, "QUEST-PAST", $"C{OpCode} rejected character={id} frame={frame.Length} armed={pastQuestsPending} town={connection.QuestTownId?.ToString() ?? "none"}; no mutation", connection.ConnectionId);
			return;
		}
		IReadOnlyList<ushort> Plan(CharacterRecord owner, IReadOnlyList<uint> done, IReadOnlyList<QuestRecord> active, IReadOnlySet<ushort> history) =>
			progression.Chain.PastStoryCompletion(owner, done, active, includeCurrentLevel: false,
				sameLevelHistory: owner.Level == options.SupportedTownMaximumLevel ? history : null);

		QuestSkipResult result;
		try
		{
			if (prepare)
			{
				var planned = sqliteCharacterStore.PreviewQuestSkip(account, id, Plan);
				if (planned == null || !connection.Session.Owns(stamp)) return;
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, PastQuestsCn115.Success(), encrypt: true)), "CN115 past main quests ready", ct);
				if (connection.Session.Owns(stamp))
					connection.PastQuestsPending = new(stamp, DateTimeOffset.UtcNow.AddMinutes(1), planned.ToHashSet());
				return;
			}
			// Revalidate inside the existing write transaction. A stale/empty preview
			// refreshes the quest UI but can never complete a newly unlocked chain.
			result = sqliteCharacterStore.SkipQuestsWithMaterials(account, id,
				progression.Chain.PastStoryMaterials,
				(owner, done, active, history) => preview!.Valid(connection.Session, DateTimeOffset.UtcNow)
					? preview.Confirm(Plan(owner, done, active, history)) : Array.Empty<ushort>());
		}
		catch (Exception ex) when (ex is SqliteException or ArgumentException or System.IO.InvalidDataException or OverflowException)
		{
			log.Write(ProtocolLogLevel.Warn, "QUEST-PAST", $"C{OpCode} character={id} rolled back: {ex.Message}; retry allowed", connection.ConnectionId);
			return;
		}
		if ((object)result == null)
        {
            log.Write(ProtocolLogLevel.Warn, "QUEST-PAST", $"C2279 character={id} no commit (quest material capacity or stale state); retry allowed", connection.ConnectionId);
			return;
		}
		if (!connection.Session.Owns(stamp)) return;
		CharacterRecord row = result.Character;
        if (result.InventoryChanged && progression.Inventory != null)
            await progression.Inventory.SendBagsAsync(connection, row, ct);
		await connection.Sink.SendAsync(progression.BuildCompletedQuestsFrame(connection, row), "CN115 past quests completed list", ct);
		await progression.SendProgressAsync(connection, row, ct);
		await connection.Sink.SendAsync(progression.BuildQuestListFrame(connection, row), "CN115 past quests available list", ct);
		uint? questTownId = connection.QuestTownId;
		if (questTownId.HasValue)
		{
			uint town = questTownId.GetValueOrDefault();
			if (result.Completed.Any((ushort quest) => progression.Chain.TownContext?.Refreshes(town, connection.QuestTownArea, quest) ?? false))
			{
				await Cn115TownQuestRefresh.SendAsync(connection, id, row.TownState, options, ct);
				log.Write(ProtocolLogLevel.Info, "QUEST-TOWN-GATES", $"Refreshed town={town} area={connection.QuestTownArea} after past quests", connection.ConnectionId);
			}
		}
		log.Write(ProtocolLogLevel.Info, "QUEST-PAST", $"C2279 character={id} level={row.Level} completed={result.Completed.Count} active={progression.Store.ActiveQuests(account, id).Count} rewards=quest-materials-only inventoryChanged={result.InventoryChanged}", connection.ConnectionId);
		return;
		IL_015f:
		array = null;
		goto IL_0162;
	}
}
