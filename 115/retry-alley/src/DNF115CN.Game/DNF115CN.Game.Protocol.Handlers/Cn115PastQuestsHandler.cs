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
		ct.ThrowIfCancellationRequested();
		var prior = connection.TakePastQuestPreparation();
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
		byte[]? body = null;
		byte group = connection.Cn115ServerNo;
		bool pastQuestsPending = prior != null && prior.Account == account && prior.Character == id
			&& prior.Group == group && ReferenceEquals(prior.Keys, cn115KeyMaterial);
		if (frame.Length == 21)
		{
			body = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		}
		else if (!prepare && frame.Length == 13)
		{
			body = Array.Empty<byte>();
		}
		bool validRequest = body != null && (prepare ? PastQuestsCn115.IsPrepareRequest(body) : PastQuestsCn115.IsCompleteRequest(body));
		CharacterRecord character = characters.Find(account, id);
		if (!validRequest || (!prepare && !pastQuestsPending) || progression.Chain == null || !(progression.Store is SqliteCharacterStore sqliteCharacterStore) || (object)character == null || !character.TutorialCompleted || character.Level <= 1 || connection.QuestAdventure != null || connection.QuestDungeonMenu || !connection.QuestTownId.HasValue)
		{
			log.Write(ProtocolLogLevel.Warn, "QUEST-PAST", $"C{OpCode} rejected character={id} frame={frame.Length} armed={pastQuestsPending} town={connection.QuestTownId?.ToString() ?? "none"}; no mutation", connection.ConnectionId);
			return;
		}
		if (prepare)
		{
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, PastQuestsCn115.Success(), encrypt: true)), "CN115 past main quests ready", ct);
			EnsureCurrentSelection();
			connection.ArmPastQuestPreparation(new(account, id, group, cn115KeyMaterial));
			log.Write(ProtocolLogLevel.Info, "QUEST-PAST", $"C1422 character={id} ready below level={character.Level}; awaiting C2279", connection.ConnectionId);
			return;
		}
		QuestSkipResult result;
		try
		{
			result = sqliteCharacterStore.SkipQuests(account, id,
				(CharacterRecord planCharacter, IReadOnlyList<uint> planCompleted, IReadOnlyList<QuestRecord> planActive) =>
				{
					// 满级角色点“完成主线任务”应与官方一致：跳过所有未完成主线，
					// 包含当前等级档，以及已经接取但仍在进行中的主线。
					bool maximumLevel = planCharacter.Level >= options.SupportedTownMaximumLevel;
					List<ushort> plan = progression.Chain
						.PastStoryCompletion(planCharacter, planCompleted, planActive, includeCurrentLevel: maximumLevel)
						.ToList();
					if (maximumLevel)
					{
						foreach (QuestRecord activeQuest in planActive)
						{
							ushort activeId = checked((ushort)activeQuest.Id);
							if (activeId != 0 && activeId != ushort.MaxValue
								&& !planCompleted.Contains(activeId) && !plan.Contains(activeId)
								&& progression.Chain.IsStory(activeId))
							{
								plan.Add(activeId);
							}
						}
					}
					return plan;
				}, group,
				quest => progression.Chain.CompletionScope(quest) == QuestCompletionScope.Account,
				quest =>
				{
					QuestCompletionCn115.Reply reply = Cn115QuestEvidence.Entries.SingleOrDefault(entry => entry.Id == quest)?.Finish
						?? new QuestCompletionCn115.Reply(quest, 0u, 0, Array.Empty<QuestCompletionCn115.Reward>(),
							Convert.FromHexString(options.QuestFinishTrailerHex), options.QuestFinishType);
					return QuestCompletionCn115.Build(reply with { Quest = quest, Experience = 0u, Rewards = Array.Empty<QuestCompletionCn115.Reward>() });
				}, EnsureCurrentSelection);
		}
		catch (Exception ex) when (((ex is SqliteException || ex is ArgumentException) ? 1 : 0) != 0)
		{
			EnsureCurrentSelection();
			connection.ArmPastQuestPreparation(prior!);
			log.Write(ProtocolLogLevel.Warn, "QUEST-PAST", $"C2279 character={id} rolled back: {ex.Message}; retry allowed", connection.ConnectionId);
			return;
		}
		if ((object)result == null)
		{
			return;
		}
		CharacterRecord row = result.Character;
		EnsureCurrentSelection();
		await connection.Sink.SendAsync(progression.BuildCompletedQuestsFrame(connection, row), "CN115 past quests completed list", ct);
		EnsureCurrentSelection();
		await progression.SendProgressAsync(connection, row, ct, IsCurrentSelection);
		EnsureCurrentSelection();
		await connection.Sink.SendAsync(progression.BuildQuestListFrame(connection, row), "CN115 past quests available list", ct);
		// 任务完成后角色身上的解锁位（channel enter quest bit / quest flags）必须重新投影并下发，
		// 否则客户端仍按旧的“未完成”状态判定，特殊频道（攻坚战等）保持锁定。
		if (progression.Inventory != null)
		{
			EnsureCurrentSelection();
			byte[] characterRefresh = progression.Inventory.BuildAppearance(connection, row);
			await connection.Sink.SendAsync(characterRefresh, "CN115 past quests character state refresh", ct);
			log.Write(ProtocolLogLevel.Info, "QUEST-PAST", $"C2279 character={id} re-sent character entity with updated unlock bits", connection.ConnectionId);
		}
		uint? questTownId = connection.QuestTownId;
		if (questTownId.HasValue)
		{
			uint town = questTownId.GetValueOrDefault();
			if (result.Completed.Any((ushort quest) => progression.Chain.TownContext?.Refreshes(town, connection.QuestTownArea, quest) ?? false))
			{
				EnsureCurrentSelection();
				await Cn115TownQuestRefresh.SendAsync(connection, id, row.TownState, options, ct);
				log.Write(ProtocolLogLevel.Info, "QUEST-TOWN-GATES", $"Refreshed town={town} area={connection.QuestTownArea} after past quests", connection.ConnectionId);
			}
		}
		log.Write(ProtocolLogLevel.Info, "QUEST-PAST", $"C2279 character={id} level={row.Level} completed={result.Completed.Count} active={progression.Store.ActiveQuests(account, id).Count} rewards=none", connection.ConnectionId);
		return;

		bool IsCurrentSelection() => connection.Session.State == SessionState.CharacterSelected
			&& connection.Session.AccountId == account && connection.Session.SelectedCharacterId == id
			&& connection.Cn115ServerNo == group && ReferenceEquals(connection.Cn115KeyMaterial, cn115KeyMaterial);

		void EnsureCurrentSelection()
		{
			ct.ThrowIfCancellationRequested();
			if (!IsCurrentSelection())
				throw new OperationCanceledException("Past-quest selected owner changed before persistence");
		}
	}
}
