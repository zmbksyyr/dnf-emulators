using System;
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
		bool pastQuestsPending = connection.PastQuestsPending;
		connection.PastQuestsPending = false;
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
		if (prepare)
		{
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, PastQuestsCn115.Success(), encrypt: true)), "CN115 past main quests ready", ct);
			connection.PastQuestsPending = true;
			log.Write(ProtocolLogLevel.Info, "QUEST-PAST", $"C1422 character={id} ready below level={character.Level}; awaiting C2279", connection.ConnectionId);
			return;
		}
		QuestSkipResult result;
		try
		{
			result = sqliteCharacterStore.SkipQuests(account, id, progression.Chain.PastStoryCompletion);
		}
		catch (Exception ex) when ((ex is SqliteException || ex is ArgumentException) ? true : false)
		{
			log.Write(ProtocolLogLevel.Warn, "QUEST-PAST", $"C2279 character={id} rolled back: {ex.Message}; retry allowed", connection.ConnectionId);
			return;
		}
		if ((object)result == null)
		{
			return;
		}
		CharacterRecord row = result.Character;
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
		log.Write(ProtocolLogLevel.Info, "QUEST-PAST", $"C2279 character={id} level={row.Level} completed={result.Completed.Count} active={progression.Store.ActiveQuests(account, id).Count} rewards=none", connection.ConnectionId);
		return;
		IL_015f:
		array = null;
		goto IL_0162;
	}
}
