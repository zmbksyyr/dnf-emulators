using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115QuestFinishHandler(ICharacterStore characters, Cn115Progression progression, Cn115Inventory inventory, Cn115ShopInventory delivery, PvfQuestRewards rewards, Cn115BootstrapOptions options, IProtocolLog log, Cn115QuestRuntime? runtime = null, Cn115Premiums? premiums = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 34;

	public Cn115SpecEvents? SpecEvents { get; init; }

	public Cn115Creatures? Creatures { get; init; }

	/// <summary>Same PVF-backed lifecycle service used by authenticated C4 selection.</summary>
	public Cn115ExpertStores? ExpertMachines { get; set; }

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 29 || frame.Span[0] != Category
			|| BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1, 2)) != OpCode
			|| BinaryPrimitives.ReadInt32LittleEndian(frame.Span.Slice(3, 4)) != frame.Length
			|| connection.Session.State != SessionState.CharacterSelected)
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
		long id = accountId.GetValueOrDefault();
		string? sessionToken = connection.Session.Token;
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		Cn115TitleSync.SelectionToken titleSelection = Cn115TitleSync.CaptureSelection(connection);
		using var selectedRequest = CancellationTokenSource.CreateLinkedTokenSource(ct, titleSelection.Cancellation);
		ct = selectedRequest.Token;
		bool IsSelected() => !ct.IsCancellationRequested
			&& Cn115TitleSync.IsCurrentSelection(connection, valueOrDefault, id, titleSelection)
			&& ReferenceEquals(connection.Session.Token, sessionToken)
			&& ReferenceEquals(connection.Cn115KeyMaterial, cn115KeyMaterial);
		void EnsureSelected()
		{
			ct.ThrowIfCancellationRequested();
			if (!IsSelected())
				throw new InvalidOperationException("Quest completion selection changed; restore committed state on login");
		}
		EnsureSelected();
		CharacterRecord characterRecord = characters.Find(valueOrDefault, id);
		if ((object)characterRecord == null)
		{
			return;
		}
        inventory.BindExpertJobs(characters);
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		if (BinaryPrimitives.ReadUInt16LittleEndian(array) != 34
			|| BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(6)) != 1
			|| BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(8)) != ushort.MaxValue
			|| !array.AsSpan(10).SequenceEqual(new byte[6]))
		{
			return;
		}
		ushort quest = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(2));
		ushort selection = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(4));
		PvfQuestChain? chain = progression.Chain;
		if (chain == null || !chain.Supports(quest))
		{
			return;
		}
		bool serverGroupScoped = chain.CompletionScope(quest) == QuestCompletionScope.ServerGroupAccount;
		bool accountScoped = chain.CompletionScope(quest) != QuestCompletionScope.Character;
		IReadOnlyList<uint> completedQuests = serverGroupScoped
			? progression.Store.CompletedGroupQuests(valueOrDefault, id, connection.Cn115ServerNo)
			: progression.Store.CompletedQuests(valueOrDefault, id);
		IReadOnlyList<QuestRecord> activeQuests = serverGroupScoped
			? progression.Store.ActiveGroupQuests(valueOrDefault, id, connection.Cn115ServerNo)
			: progression.Store.ActiveQuests(valueOrDefault, id);
	bool hasCurrentAttempt = activeQuests.Any(q => q.Id == quest);
		bool hasFinishableAttempt = activeQuests.Any(q => q.Id == quest && q.Remaining == 0);
		Cn115QuestEvidence.Entry entry = Cn115QuestEvidence.Entries.SingleOrDefault((Cn115QuestEvidence.Entry e) => e.Id == quest);
		byte slots = 0;
        bool refreshBags = true;
		QuestFinishResult result;
		CreatureEvolutionChange? evolution = null;
		if (completedQuests.Contains(quest) && !hasCurrentAttempt)
		{
			byte[] replayResponse = new byte[1] { 1 };
			if (accountScoped)
			{
				QuestCompletionCn115.Reply reply = entry?.Finish ?? new QuestCompletionCn115.Reply(quest, 0u, 0, Array.Empty<QuestCompletionCn115.Reward>(), Convert.FromHexString(options.QuestFinishTrailerHex), options.QuestFinishType);
				replayResponse = QuestCompletionCn115.Build(reply with { Quest = quest, Experience = 0u, Rewards = Array.Empty<QuestCompletionCn115.Reward>() });
			}
			EnsureSelected();
			result = serverGroupScoped
				? progression.Store.FinishGroupQuest(valueOrDefault, id, connection.Cn115ServerNo, quest, 0u, characterRecord.Level, replayResponse, Array.Empty<QuestRewardRecord>())
				: progression.Store.FinishQuest(valueOrDefault, id, quest, 0u, characterRecord.Level, replayResponse, Array.Empty<QuestRewardRecord>(), accountScoped);
		}
		else
		{
			IReadOnlyDictionary<ushort, byte> answers = progression.Store is SqliteCharacterStore answerStore
				? (serverGroupScoped ? answerStore.GroupQuestAnswers(valueOrDefault, id, connection.Cn115ServerNo) : answerStore.QuestAnswers(valueOrDefault, id))
				: new Dictionary<ushort, byte>();
			if (!progression.Chain.AnswerAllows(characterRecord, quest, completedQuests, connection.Cn115ServerNo) || (progression.Chain.Objective(quest) is PvfQuestObjectives.Question { Choices: >0 } && !answers.ContainsKey(quest)) || !hasFinishableAttempt)
			{
				return;
			}
			QuestMaterialConsumption questMaterialConsumption = runtime?.Materials(characterRecord, quest) ?? ((progression.Chain?.Objective(quest) is PvfQuestObjectives.Collect) ? null : new QuestMaterialConsumption(Array.Empty<QuestItemConsumption>(), new Dictionary<uint, uint>()));
			if ((object)questMaterialConsumption == null)
			{
				return;
			}
			QuestItemConsumption[] items = questMaterialConsumption.Items;
			PvfQuestRewards.Reward reward;
			try { reward = rewards.Read(quest, characterRecord, selection); }
			catch (InvalidDataException ex)
			{
				log.Write(ProtocolLogLevel.Warn, "QUEST", $"Rejected quest={quest} reward selection={selection}: {ex.Message}", connection.ConnectionId);
				return;
			}
			if (reward.CreatureEvolution != null)
			{
				if (Creatures == null)
				{
					throw new InvalidDataException("Creature evolution service is unavailable");
				}
				evolution = Creatures.PlanEvolution(characterRecord, reward.CreatureEvolution);
			}
			List<QuestCompletionCn115.Reward> list = new List<QuestCompletionCn115.Reward>();
			int num = premiums?.ExperienceBonusPercent(valueOrDefault) ?? 0;
			List<QuestRewardRecord> list2;
			byte[] response;
			CharacterRecord characterRecord2;
			InventoryStackUpdate[] array4;
			int num4;
			checked
			{
				if (num > 0)
				{
					reward = reward with
					{
						Experience = (uint)Math.Min(Cn115Premiums.ApplyExperienceBonus(reward.Experience, num), Math.Max(0L, rewards.MaximumExperience(options.SupportedTownMaximumLevel) - characterRecord.Experience))
					};
				}
				if (options.StoryExperienceHandoffEnabled)
				{
					reward = reward with
					{
						Experience = progression.Chain.CompletionExperience(quest, characterRecord, completedQuests, activeQuests, reward.Experience, rewards, options.SupportedTownMaximumLevel)
					};
				}
				list2 = new List<QuestRewardRecord>();
				if (reward.Gold > 0)
				{
					byte[] array2 = new byte[13];
					BinaryPrimitives.WriteUInt32LittleEndian(array2, (uint)reward.Gold);
					list.Add(new QuestCompletionCn115.Reward(0, 0u, array2));
					list2.Add(new QuestRewardRecord(0u, array2, null, reward.Gold));
				}
				Dictionary<long, QuestItemConsumption> costs = items.ToDictionary((QuestItemConsumption m) => m.Expected.Instance);
				InventoryItemRecord[] stored = (from result2 in inventory.Items(characterRecord).Select(delegate(InventoryItemRecord inventoryItemRecord)
					{
						if (!costs.TryGetValue(inventoryItemRecord.Instance, out var value))
						{
							return inventoryItemRecord;
						}
						byte[] remainingState = value.RemainingState;
						return (remainingState == null) ? null : inventoryItemRecord with
						{
							State = remainingState
						};
					})
					where (object)result2 != null
					select (result2)).ToArray();
				// 称号（[equipment type] = [title name]）不属于背包装备/可堆叠物品，
				// 由 Cn115TitleCollectWiring 发放；若混入背包规划会以 Missing item 抛错导致整个交付回滚。
				static bool Placeable(Cn115ShopInventory shop, uint id)
				{
					try
					{
						shop.Destination(id);
						return true;
					}
					catch (InvalidDataException)
					{
						return false;
					}
				}
				(uint Id, uint Count)[] plannedRewards = reward.Items
					.Where((PvfQuestRewards.Item item3) => Placeable(delivery, item3.Id))
					.Select((PvfQuestRewards.Item item3) => (Id: item3.Id, Count: (uint)item3.Count))
					.ToArray();
				int skippedNonInventory = reward.Items.Count() - plannedRewards.Length;
				if (skippedNonInventory > 0)
				{
					log.Write(ProtocolLogLevel.Info, "QUEST", $"Quest {quest} rewards: {skippedNonInventory} non-inventory entries (titles) handled by title system", connection.ConnectionId);
				}
				Cn115StackGrantPlanner.Plan plan = delivery.Plan(stored, plannedRewards, null, null, options.QuestEquipmentQuality, allowQuestItems: true);
				if ((object)plan == null)
				{
					log.Write(ProtocolLogLevel.Warn, "QUEST", "Quest inventory is full; no reward committed", connection.ConnectionId);
					return;
				}
				Dictionary<uint, int> rewardOrder = (from row in reward.Items.Select((PvfQuestRewards.Item item3, int index) => (Id: item3.Id, index: index))
					group row by row.Id).ToDictionary((IGrouping<uint, (uint Id, int index)> group) => group.Key, (IGrouping<uint, (uint Id, int index)> group) => group.Min(((uint Id, int index) row) => row.index));
				foreach (var item3 in from row in plan.NewItems.Select((CashShopDelivery cashShopDelivery) => ((int Order, ItemAddress Address, CashShopDelivery Item, InventoryStackUpdate Update))(Order: rewardOrder[cashShopDelivery.Item], Address: cashShopDelivery.Address, Item: cashShopDelivery, Update: null)).Concat(plan.Updates.Select((InventoryStackUpdate update) => ((int Order, ItemAddress Address, CashShopDelivery Item, InventoryStackUpdate Update))(Order: rewardOrder[update.Before.Item], Address: update.Before.Address, Item: null, Update: update)))
					orderby row.Order, row.Address.Space, row.Address.Slot
					select row)
				{
					CashShopDelivery item = item3.Item;
					if ((object)item != null)
					{
						byte[] state = item.State.AsSpan(6, 13).ToArray();
						list.Add(new QuestCompletionCn115.Reward((ushort)item.Address.Slot, item.Item, state));
						list2.Add(new QuestRewardRecord(item.Item, state, new QuestInventoryGrant(item.Address, item.State, item.Sockets, item.Auxiliary), 0L));
						continue;
					}
					InventoryStackUpdate item2 = item3.Update;
					if ((object)item2 != null)
					{
						byte[] array3 = item2.After.AsSpan(6, 13).ToArray();
						uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(item2.Before.State.AsSpan(6));
						uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(item2.After.AsSpan(6));
						BinaryPrimitives.WriteUInt32LittleEndian(array3, num3 - num2);
						list.Add(new QuestCompletionCn115.Reward((ushort)item2.Before.Address.Slot, item2.Before.Item, array3));
						list2.Add(new QuestRewardRecord(item2.Before.Item, array3, null, 0L));
					}
				}
				if (list.Count > 255)
				{
					return;
				}
				QuestCompletionCn115.Reply reply = entry?.Finish ?? new QuestCompletionCn115.Reply(quest, 0u, 0, Array.Empty<QuestCompletionCn115.Reward>(), Convert.FromHexString(options.QuestFinishTrailerHex), options.QuestFinishType);
				if (Cn115CheckpointQuests.Verified(quest, progression.Chain.Objective(quest)))
				{
					reply = reply with
					{
						Type = 103
					};
				}
				response = QuestCompletionCn115.Build(reply with
				{
					Quest = quest,
					Experience = reward.Experience,
					Rewards = list.ToArray()
				});
				long experience = characterRecord.Experience + reward.Experience;
				characterRecord2 = characterRecord with
				{
					Experience = experience,
					Level = rewards.Level(experience)
				};
				progression.BuildExperienceFrame(connection, characterRecord2);
				progression.BuildQuestListFrame(connection, characterRecord2);
				inventory.BuildBags(connection, characterRecord);
				array4 = plan.Updates.Where((InventoryStackUpdate update) => !costs.ContainsKey(update.Before.Instance)).ToArray();
				foreach (InventoryStackUpdate item4 in plan.Updates.Where((InventoryStackUpdate update) => costs.ContainsKey(update.Before.Instance)))
				{
					costs[item4.Before.Instance] = costs[item4.Before.Instance]with
					{
						RemainingState = item4.After
					};
				}
				items = items.Select((QuestItemConsumption material) => costs[material.Expected.Instance]).ToArray();
				int? slotExpansion = reward.SlotExpansion;
				if (slotExpansion.HasValue)
				{
					int valueOrDefault2 = slotExpansion.GetValueOrDefault();
					num4 = EquipmentSlotLocksCn115.Bit(valueOrDefault2);
				}
				else
				{
					num4 = 0;
				}
			}
			slots = (byte)num4;
            refreshBags = list2.Count != 0 || items.Length != 0 || questMaterialConsumption.Shared.Count != 0
                || array4.Length != 0 || slots != 0 || reward.ExpertJob.HasValue || evolution != null
                || characterRecord2.Level != characterRecord.Level;
			EnsureSelected();
			if (serverGroupScoped)
				result = progression.Store.FinishGroupQuest(valueOrDefault, id, connection.Cn115ServerNo, quest, reward.Experience, characterRecord2.Level, response, list2, items, array4, slots, questMaterialConsumption.Shared, reward.ExpertJob, evolution);
			else
			{
				result = (items.Length == 0 && questMaterialConsumption.Shared.Count == 0 && array4.Length == 0 && slots == 0 && !reward.ExpertJob.HasValue && evolution == null) ? progression.Store.FinishQuest(valueOrDefault, id, quest, reward.Experience, characterRecord2.Level, response, list2, accountScoped) : ((progression.Store is SqliteCharacterStore sqliteCharacterStore2) ? sqliteCharacterStore2.FinishQuest(valueOrDefault, id, quest, reward.Experience, characterRecord2.Level, response, list2, items, array4, slots, questMaterialConsumption.Shared, reward.ExpertJob, evolution, accountScoped) : null);
			}
		}
		if ((object)result == null || result.Response.Length == 0)
		{
			return;
		}
		EnsureSelected();
        // Only an accepted, newly delivered quest counts. Receipt replays must not advance a new slot.
        if (result.FirstDelivery)
            Cn115MainMissionBusiness.Record(connection, new MainMissionSignal($"quest-finish:{id}:{quest}", "clear quest"),
                log, valueOrDefault, id);
        // Only the four original, supported expert unlock quests can establish
        // the profession. Reconcile the missing machine after the durable quest
        // commit, including a receipt replay after interrupted post-commit work.
        // InitializeSelected rechecks account/character/job and never repairs an
        // existing machine, charges gold, or creates one for a non-machine job.
        if (ExpertMachines != null && quest is 2702 or 2708 or 2710 or 2712)
        {
            try { Cn115ExpertRepairRegistration.InitializeSelected(ExpertMachines, connection, result.Character); }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException or ArgumentException or OverflowException)
            {
                log.Write(ProtocolLogLevel.Warn, "EXPERT-INIT", "Committed unlock machine initialization pending: " + ex.Message, connection.ConnectionId);
            }
            EnsureSelected();
        }
		// 交任务成功后定向核对称号簿成就，按 PVF titlebook.etc 的 quest→item 映射幂等发放。
		TitleGrantReportCn115 titleGrant = Cn115TitleCollectWiring.OnQuestFinished(valueOrDefault, id, quest, connection.ConnectionId, log);
		Cn115TitleCollectWiring.StageCommittedEntries(connection, valueOrDefault, id, titleGrant, titleSelection, IsSelected, log);
		int num5;
		if (result.FirstDelivery)
		{
			QuestAdventureState questAdventure = connection.QuestAdventure;
			if (questAdventure != null && questAdventure.Settled && questAdventure.Profile.Quest == quest)
			{
				PvfQuestChain chain2 = progression.Chain;
				if (chain2 != null)
				{
				IReadOnlyList<uint> completedAfterFinish = serverGroupScoped ? progression.Store.CompletedGroupQuests(valueOrDefault, id, connection.Cn115ServerNo) : progression.Store.CompletedQuests(valueOrDefault, id);
				IReadOnlyList<QuestRecord> activeAfterFinish = serverGroupScoped ? progression.Store.ActiveGroupQuests(valueOrDefault, id, connection.Cn115ServerNo) : progression.Store.ActiveQuests(valueOrDefault, id);
				(ushort, byte)? tuple = chain2.Handoff(quest, result.Character, completedAfterFinish, activeAfterFinish, options.SupportedTownMaximumLevel);
					if (tuple.HasValue)
					{
						num5 = ((tuple.GetValueOrDefault().Item2 <= result.Character.Level) ? 1 : 0);
						goto IL_0c9e;
					}
				}
			}
		}
		num5 = 0;
		goto IL_0c9e;
		IL_0c9e:
		bool flag = (byte)num5 != 0;
		byte[] array5 = progression.BuildQuestListFrame(connection, result.Character);
		List<byte> list3 = new List<byte>();
		list3.AddRange(flag ? ((IEnumerable<byte>)array5) : ((IEnumerable<byte>)Array.Empty<byte>()));
		list3.AddRange(GamePacketCn115.Seal(1, 34, Cn115PacketCipher.Transform(cn115KeyMaterial, 34, result.Response, encrypt: true)));
		list3.AddRange(progression.BuildCompletedQuestsFrame(connection, result.Character));
		list3.AddRange(flag ? ((IEnumerable<byte>)Array.Empty<byte>()) : ((IEnumerable<byte>)array5));
		if (quest is 2702 or 2708 or 2710 or 2712)
		{
			CharacterExpertJobRecord? unlocked = characters.FindExpertJob(valueOrDefault, id);
			if (unlocked != null)
			{
                EnsureSelected();
                // The durable unlock must update the profile read by the UI in this login.
                // Keep N2 in the committed completion batch ahead of N205/N558.
                list3.AddRange(inventory.BuildAppearance(connection, result.Character));
				byte[]? expertInfo = Cn115ExpertJobInfoWire.BuildForCharacter(id, unlocked, ExpertMachines);
				if (expertInfo != null) list3.AddRange(GamePacketCn115.Seal(0, Cn115ExpertJobInfoWire.OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, Cn115ExpertJobInfoWire.OpCode, expertInfo, encrypt: true)));
				byte[] expertTable = Cn115ExpertJobTableWire.BuildPlain((ushort)id, (uint)unlocked.Level, (uint)unlocked.Experience);
				list3.AddRange(GamePacketCn115.Seal(0, Cn115ExpertJobTableWire.OpCode, Cn115PacketCipher.Transform(cn115KeyMaterial, Cn115ExpertJobTableWire.OpCode, expertTable, encrypt: true)));
				log.Write(ProtocolLogLevel.Info, "EXPERT", $"C{quest} unlock -> op205 job={unlocked.Job} level={unlocked.Level} exp={unlocked.Experience}", connection.ConnectionId);
				log.Write(ProtocolLogLevel.Info, "EXPERT", $"C{quest} unlock -> op558 id={id} kind={Cn115ExpertJobTableWire.ExpertProgressKind} level={unlocked.Level}", connection.ConnectionId);
                log.Write(ProtocolLogLevel.Info, "EXPERT", $"C{quest} unlock -> N2 profile job={unlocked.Job} experience={unlocked.Experience}", connection.ConnectionId);
			}
		}
		byte[] array6 = list3.ToArray();
		EnsureSelected();
        if (connection.Sink is IGuardedPacketSink guarded)
        {
            if (!await guarded.SendGuardedAsync(array6, "CN115 committed quest delivery and successor snapshot", IsSelected, ct)) return;
        }
        else
        {
            EnsureSelected();
            await connection.Sink.SendAsync(array6, "CN115 committed quest delivery and successor snapshot", ct);
        }
		EnsureSelected();
		// A failed post-commit delivery is retried from the durable receipt. The
		// established N291 projection removes completed attempts from the client;
		// preserve the original combined S34/N342/N21 ordering before refreshing it.
		if (!result.FirstDelivery)
		{
			await progression.SendProgressAsync(connection, result.Character, ct);
			EnsureSelected();
		}
		await Cn115TitleCollectWiring.SyncQuestFinishedForSelectionAsync(connection, valueOrDefault, id, titleGrant, log, ct, titleSelection, IsSelected);
		EnsureSelected();
		// Keep receipt replay repair. A pure conversation cannot change the inventory.
        if (refreshBags || !result.FirstDelivery)
            await inventory.SendBagsAsync(connection, result.Character, ct, IsSelected, includeAncillary: evolution == null);
		EnsureSelected();
		if (evolution != null && Creatures != null)
		{
			await Creatures.SendListAsync(connection, result.Character, ct, IsSelected);
			EnsureSelected();
			await Creatures.SendGrowthAsync(connection, result.Character, ct);
			EnsureSelected();
			log.Write(ProtocolLogLevel.Info, "CREATURE-EVOLUTION", $"Committed quest={quest} instance={evolution.Instance} source={evolution.SourceItem} output={evolution.OutputItem}", connection.ConnectionId);
		}
		await progression.SendExperienceAsync(connection, result.Character, ct, IsSelected);
		EnsureSelected();
		if (slots != 0)
		{
			byte[]? stats = inventory.BuildStats(connection, result.Character, IsSelected);
			EnsureSelected();
			if (stats == null)
				return;
			await connection.Sink.SendAsync(stats, "CN115 equipment slot unlock stats", ct);
			EnsureSelected();
			log.Write(ProtocolLogLevel.Info, "QUEST-SLOT", $"Unlocked equipment slots=0x{result.Character.EquipmentSlots:X2} quest={quest}", connection.ConnectionId);
		}
		if (connection.QuestAdventure == null && !connection.QuestDungeonMenu)
		{
			uint? questTownId = connection.QuestTownId;
			if (questTownId.HasValue)
			{
				uint town = questTownId.GetValueOrDefault();
				PvfQuestChain? chain3 = progression.Chain;
				if (chain3 != null && chain3.TownContext?.Refreshes(town, connection.QuestTownArea, quest) == true)
				{
					await Cn115TownQuestRefresh.SendAsync(connection, id, result.Character.TownState, options, ct);
						EnsureSelected();
					log.Write(ProtocolLogLevel.Info, "QUEST-TOWN-GATES", $"Refreshed town={town} area={connection.QuestTownArea} after quest={quest}", connection.ConnectionId);
				}
			}
		}
		if (result.FirstDelivery)
		{
			Cn115SpecEvents specEvents = SpecEvents;
			if (specEvents != null)
			{
				await specEvents.RecordAsync(connection, result.Character, "clear quest", new int[1] { quest }, ct);
			}
		}
	}
}
