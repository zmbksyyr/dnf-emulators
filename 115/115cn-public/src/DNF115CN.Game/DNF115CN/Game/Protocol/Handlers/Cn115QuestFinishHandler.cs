using System;
using System.Buffers.Binary;
using System.Collections.Generic;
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

	public Cn115SpecEvents? SpecEvents { get; set; }

	public Cn110ExpertJobs? ExpertJobs { get; set; }

	public Cn115AiCompanionService? AiCompanions { get; set; }

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (frame.Length != 29 || connection.Session.State != SessionState.CharacterSelected)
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
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		CharacterRecord characterRecord = characters.Find(valueOrDefault, id);
		if ((object)characterRecord == null)
		{
			return;
		}
		byte[] array = Cn115PacketCipher.Transform(cn115KeyMaterial, OpCode, frame.Span.Slice(13), encrypt: false);
		if (BinaryPrimitives.ReadUInt16LittleEndian(array) != 34 || !((ReadOnlySpan<byte>)array.AsSpan(4)).SequenceEqual((ReadOnlySpan<byte>)Convert.FromHexString("ffff0100ffff000000000000")))
		{
			return;
		}
		ushort quest = BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(2));
		PvfQuestChain? chain = progression.Chain;
		if (chain == null || !chain.Supports(quest))
		{
			return;
		}
		Cn115QuestEvidence.Entry entry = Cn115QuestEvidence.Entries.SingleOrDefault((Cn115QuestEvidence.Entry e) => e.Id == quest);
		byte slots = 0;
		QuestFinishResult result;
		if (progression.Store.CompletedQuests(valueOrDefault, id).Contains(quest))
		{
			result = progression.Store.FinishQuest(valueOrDefault, id, quest, 0u, characterRecord.Level, new byte[1] { 1 }, Array.Empty<QuestRewardRecord>());
		}
		else
		{
			if (!progression.Chain.AnswerAllows(characterRecord, quest, progression.Store.CompletedQuests(valueOrDefault, id)) || (progression.Chain.Objective(quest) is PvfQuestObjectives.Question { Choices: >0 } && (!(progression.Store is SqliteCharacterStore sqliteCharacterStore) || !sqliteCharacterStore.QuestAnswers(valueOrDefault, id).ContainsKey(quest))) || !progression.Store.ActiveQuests(valueOrDefault, id).Any((QuestRecord q) => q.Id == quest && q.Remaining == 0))
			{
				return;
			}
			QuestMaterialConsumption questMaterialConsumption = runtime?.Materials(characterRecord, quest) ?? ((progression.Chain?.Objective(quest) is PvfQuestObjectives.Collect) ? null : new QuestMaterialConsumption(Array.Empty<QuestItemConsumption>(), new Dictionary<uint, uint>()));
			if ((object)questMaterialConsumption == null)
			{
				return;
			}
			QuestItemConsumption[] items = questMaterialConsumption.Items;
			PvfQuestRewards.Reward reward = rewards.Read(quest, characterRecord);
            Cn110ExpertJobGrant? expertGrant = null;
            if (reward.ExpertJob is byte expertJob)
            {
                expertGrant = ExpertJobs?.Prepare(characterRecord, expertJob);
                if (expertGrant == null) return;
                // Validate all job-specific output before consuming quest materials.
                ExpertJobs!.StatePayload(characterRecord, new(expertJob, 0, expertGrant.MachineLevel, expertGrant.Endurance));
            }
			List<QuestCompletionCn115.Reward> list = new List<QuestCompletionCn115.Reward>();
			int num = checked((premiums?.ExperienceBonusPercent(valueOrDefault) ?? 0) + inventory.ExperiencePotionPercent(characterRecord, quest:true));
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
						Experience = progression.Chain.CompletionExperience(quest, characterRecord, progression.Store.CompletedQuests(valueOrDefault, id), progression.Store.ActiveQuests(valueOrDefault, id), reward.Experience, rewards, options.SupportedTownMaximumLevel)
					};
				}
				reward = reward with { Experience = Cn110CharacterBulk.QuestExperience(characterRecord.Experience, reward.Experience, rewards.MaximumExperience(options.SupportedTownMaximumLevel)) };
                list2 = new List<QuestRewardRecord>();
				if (reward.Gold > 0)
				{
					byte[] array2 = new byte[13];
					BinaryPrimitives.WriteUInt32LittleEndian(array2, (uint)reward.Gold);
					list.Add(new QuestCompletionCn115.Reward(0, 0u, array2));
					list2.Add(new QuestRewardRecord(0u, array2, null, reward.Gold));
				}
				Dictionary<long, QuestItemConsumption> costs = items.ToDictionary((QuestItemConsumption m) => m.Expected.Instance);
				InventoryItemRecord[] stored = (from result2 in inventory.Items(characterRecord).Select((InventoryItemRecord inventoryItemRecord) =>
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
				Cn115StackGrantPlanner.Plan plan = delivery.Plan(stored, reward.Items.Select((PvfQuestRewards.Item item3) => (Id: item3.Id, (uint)item3.Count)).ToArray(), null, null, options.QuestEquipmentQuality, allowQuestItems: true, avatarLastSlot: inventory.AvatarLastSlot(characterRecord));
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
                if (expertGrant != null)
                {
                    if (list.Count != 0) throw new System.IO.InvalidDataException("Expert job completion cannot carry reward rows");
                    response = Cn110ExpertJobs.Completion(quest, reply.Type, reward.Experience, expertGrant.Job);
                }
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
					costs[item4.Before.Instance] = costs[item4.Before.Instance] with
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
			if (progression.Store is not SqliteCharacterStore && items.Length == 0 && questMaterialConsumption.Shared.Count == 0 && array4.Length == 0 && slots == 0 && expertGrant == null && !chain.IsStoryBook(quest))
			{
				result = progression.Store.FinishQuest(valueOrDefault, id, quest, reward.Experience, characterRecord2.Level, response, list2);
			}
			else
			{
				result = ((progression.Store is SqliteCharacterStore sqliteCharacterStore2) ? sqliteCharacterStore2.FinishQuest(valueOrDefault, id, quest, reward.Experience, characterRecord2.Level, response, list2, items, array4, slots, questMaterialConsumption.Shared, expertGrant, storyBook: chain.IsStoryBook(quest), expectedExperience: characterRecord.Experience) : null);
			}
		}
		if ((object)result == null || result.Response.Length == 0)
		{
			return;
		}
		int num5;
		if (result.FirstDelivery)
		{
			QuestAdventureState questAdventure = connection.QuestAdventure;
			if (questAdventure != null && questAdventure.Settled && questAdventure.Profile.Quest == quest)
			{
				PvfQuestChain chain2 = progression.Chain;
				if (chain2 != null)
				{
					(ushort, byte)? tuple = chain2.Handoff(quest, result.Character, progression.Store.CompletedQuests(valueOrDefault, id), progression.Store.ActiveQuests(valueOrDefault, id), options.SupportedTownMaximumLevel);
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
		list3.AddRange(flag ? array5 : Array.Empty<byte>());
		list3.AddRange(GamePacketCn115.Seal(1, 34, Cn115PacketCipher.Transform(cn115KeyMaterial, 34, result.Response, encrypt: true)));
		list3.AddRange(progression.BuildCompletedQuestsFrame(connection, result.Character));
		list3.AddRange(flag ? Array.Empty<byte>() : array5);
		bool leveled = result.FirstDelivery && result.Character.Level != characterRecord.Level;
        if (leveled) await progression.SendExperienceAsync(connection, result.Character, ct);
        byte[] array6 = list3.ToArray();
		await connection.Sink.SendAsync(array6, "CN115 committed quest delivery and successor snapshot", ct);
        if (chain.IsStoryBook(quest) && inventory.StoryBooks != null) await inventory.StoryBooks.RestoreAsync(connection, result.Character, ct);
        if (ExpertJobs != null)
        {
            await ExpertJobs.SendAsync(connection, result.Character, ct);
            if (result.Response.Length == 16 && result.Response[8] == 20 && result.Response[9] is >= 1 and <= 4)
                await connection.Sink.SendAsync(inventory.BuildAppearance(connection, result.Character), "CN115 granted expert job identity", ct);
        }
		await inventory.SendBagsAsync(connection, result.Character, ct);
		if (!leveled) await progression.SendExperienceAsync(connection, result.Character, ct);
		if (slots != 0)
		{
			await connection.Sink.SendAsync(inventory.BuildStats(connection, result.Character), "CN115 equipment slot unlock stats", ct);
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
					log.Write(ProtocolLogLevel.Info, "QUEST-TOWN-GATES", $"Refreshed town={town} area={connection.QuestTownArea} after quest={quest}", connection.ConnectionId);
				}
			}
		}
		Cn115SpecEvents specEvents = SpecEvents;
		if (specEvents != null)
		{
			await specEvents.RecordCompletionAsync(connection, result.Character, "clear quest",
				new int[1] { quest }, Cn110DefaultSpecReceiptR72.QuestContent,
				Cn110DefaultSpecReceiptR72.QuestRun(quest), ct);
		}
		if (result.FirstDelivery && AiCompanions != null)
		{
			AiCompanionQuestSyncSummary aiQuestSync = AiCompanions.OnLeaderFinishQuest(valueOrDefault, id, quest);
			foreach (string notice in aiQuestSync.LevelUpMessages)
			{
				if (connection.Cn115KeyMaterial is { Length: 334 })
				{
					await Cn115RaidRecruitment.Send(connection, 0, 488, Cn110RaidWave3.Notice(notice), ct);
				}
			}
		}
	}
}
