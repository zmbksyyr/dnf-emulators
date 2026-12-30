using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115QuestRuntime(SqliteCharacterStore characters, PvfQuestChain chain, Cn115Inventory? inventory)
{
	public Cn115DevilContracts? DevilContracts { get; init; }

    public TimeProvider Clock { get; init; } = TimeProvider.System;

	public bool CheckpointRetired(CharacterRecord character, PvfQuestObjectives.Run run, ushort boundQuest, int monster, int gridX, int gridY, byte? serverGroup = null)
	{
		if (!chain.Supports(boundQuest) || !(chain.Objective(boundQuest) is PvfQuestObjectives.Checkpoints checkpoints) || checkpoints.Dungeon != run.Dungeon || (checkpoints.Difficulty != -1 && checkpoints.Difficulty != run.Difficulty))
		{
			return false;
		}
		QuestRecord questRecord = ActiveRows(character, serverGroup).SingleOrDefault((QuestRecord q) => q.Id == boundQuest);
		if (!Cn115CheckpointQuests.Supported(boundQuest, checkpoints))
		{
			return false;
		}
		bool flag = Cn115CheckpointQuests.Verified(boundQuest, checkpoints);
		uint num = (flag ? Cn115CheckpointQuests.ProgressMask(boundQuest, checkpoints) : 0u);
		if ((object)questRecord == null || questRecord.Remaining == 0 || (flag ? ((questRecord.Remaining & ~num) != 0) : (questRecord.Remaining > checkpoints.Targets.Length)))
		{
			return false;
		}
		bool flag2 = false;
		for (int num2 = 0; num2 < checkpoints.Targets.Length; num2++)
		{
			PvfQuestObjectives.CheckpointTarget checkpointTarget = checkpoints.Targets[num2];
			if (checkpointTarget.Monster == monster && (checkpointTarget.X == -1 || (checkpointTarget.X == gridX && checkpointTarget.Y == gridY)))
			{
				string eventKey = $"checkpoint:{num2}:{checkpointTarget.Monster}:{checkpointTarget.X}:{checkpointTarget.Y}";
				uint? num3 = flag
					? serverGroup.HasValue && chain.CompletionScope(boundQuest) == QuestCompletionScope.ServerGroupAccount
						? characters.RecordGroupQuestFlagEvent(character.AccountId, character.Id, serverGroup.Value, boundQuest, eventKey, num, Cn115CheckpointQuests.TargetFlag(num2))
						: characters.RecordQuestFlagEvent(character.AccountId, character.Id, boundQuest, eventKey, num, Cn115CheckpointQuests.TargetFlag(num2))
					: serverGroup.HasValue && chain.CompletionScope(boundQuest) == QuestCompletionScope.ServerGroupAccount
						? characters.RecordGroupQuestEvent(character.AccountId, character.Id, serverGroup.Value, boundQuest, eventKey, checked((uint)checkpoints.Targets.Length))
						: characters.RecordQuestEvent(character.AccountId, character.Id, boundQuest, eventKey, checked((uint)checkpoints.Targets.Length));
				bool num4 = flag2;
				int num5;
				if (num3.HasValue)
				{
					uint valueOrDefault = num3.GetValueOrDefault();
					num5 = ((valueOrDefault < questRecord.Remaining) ? 1 : 0);
				}
				else
				{
					num5 = 0;
				}
				flag2 = (byte)((num4 ? 1u : 0u) | (uint)num5) != 0;
			}
		}
		return flag2;
	}

	private IReadOnlyList<QuestRecord> ActiveRows(CharacterRecord character, byte? serverGroup)
	{
		return serverGroup.HasValue
			? characters.ActiveGroupQuests(character.AccountId, character.Id, serverGroup.Value)
			: characters.ActiveQuests(character.AccountId, character.Id);
	}

	private IReadOnlyList<uint> CompletedRows(CharacterRecord character, byte? serverGroup)
	{
		return serverGroup.HasValue
			? characters.CompletedGroupQuests(character.AccountId, character.Id, serverGroup.Value)
			: characters.CompletedQuests(character.AccountId, character.Id);
	}

	private bool CompleteObjective(CharacterRecord character, ushort quest, byte? serverGroup)
	{
		return serverGroup.HasValue && chain.CompletionScope(quest) == QuestCompletionScope.ServerGroupAccount
			? characters.CompleteGroupQuestObjective(character.AccountId, character.Id, serverGroup.Value, quest)
			: characters.CompleteQuestObjective(character.AccountId, character.Id, quest);
	}

	private IEnumerable<(QuestRecord State, PvfQuestObjectives.Objective Rule)> Active(CharacterRecord character, byte? serverGroup = null)
	{
		return from q in chain.VisibleActive(character, CompletedRows(character, serverGroup), ActiveRows(character, serverGroup), serverGroup)
			select (q: q, chain.Objective(q.Id)) into p
			where (object)p.Item2 != null
			select (q: p.q, p.Item2);
	}

	public bool Monster(CharacterRecord character, PvfQuestObjectives.Run run, int template, string eventKey, byte? serverGroup = null)
	{
		bool flag = false;
		foreach (var (questRecord, objective) in Active(character, serverGroup))
		{
			if (questRecord.Remaining != 0 && objective is PvfQuestObjectives.Hunt hunt && PvfQuestObjectives.Matches(hunt, run, template))
			{
				bool num = flag;
				uint? num2 = serverGroup.HasValue && chain.CompletionScope(questRecord.Id) == QuestCompletionScope.ServerGroupAccount
					? characters.RecordGroupQuestEvent(character.AccountId, character.Id, serverGroup.Value, questRecord.Id, eventKey, checked((uint)hunt.Count))
					: characters.RecordQuestEvent(character.AccountId, character.Id, questRecord.Id, eventKey, checked((uint)hunt.Count));
				int num3;
				if (num2.HasValue)
				{
					uint valueOrDefault = num2.GetValueOrDefault();
					num3 = ((valueOrDefault != questRecord.Remaining) ? 1 : 0);
				}
				else
				{
					num3 = 0;
				}
				flag = (byte)((num ? 1u : 0u) | (uint)num3) != 0;
			}
		}
		return flag;
	}

	public DungeonQuestProgress[] ClearPlan(CharacterRecord character, PvfQuestObjectives.Run run, int? clearedLayerMap = null, byte? serverGroup = null)
	{
		return (from p in (from p in Active(character, serverGroup)
				where p.State.Remaining != 0
				select p).Select<(QuestRecord, PvfQuestObjectives.Objective), DungeonQuestProgress>(delegate((QuestRecord State, PvfQuestObjectives.Objective Rule) p)
			{
				ushort id = p.State.Id;
				uint remaining = p.State.Remaining;
				PvfQuestObjectives.Objective item = p.Rule;
				uint remaining2;
				if (!(item is PvfQuestObjectives.ClearMap clearMap))
				{
					if (item is PvfQuestObjectives.ClearDungeon rule)
					{
						remaining2 = PvfQuestObjectives.Advance(rule, run, p.State.Remaining);
						goto IL_00aa;
					}
				}
				else
				{
					PvfQuestObjectives.ClearMap rule2 = clearMap;
					if (PvfQuestObjectives.Matches(rule2, run))
					{
						goto IL_007f;
					}
					if (clearedLayerMap.HasValue)
					{
						int valueOrDefault = clearedLayerMap.GetValueOrDefault();
						if (PvfQuestObjectives.Matches(rule2, run with
						{
							Map = valueOrDefault
						}))
						{
							goto IL_007f;
						}
					}
				}
				remaining2 = p.State.Remaining;
				goto IL_00aa;
				IL_007f:
				remaining2 = 0u;
				goto IL_00aa;
				IL_00aa:
				return new DungeonQuestProgress(id, remaining, remaining2);
			})
			where p.Remaining < p.Expected
			select p).ToArray();
	}

	public SpecialDungeonQuestProgress[] SpecialEventPlan(CharacterRecord character, PvfQuestObjectives.Run run, int monster, string eventKey, bool roomCleared, bool dungeonCleared, byte? serverGroup = null)
	{
		SpecialDungeonOwner owner = new SpecialDungeonOwner(character.AccountId, character.Id);
		return (from p in (from p in Active(character, serverGroup)
				where p.State.Remaining != 0
				select p).Select<(QuestRecord, PvfQuestObjectives.Objective), SpecialDungeonQuestProgress>(delegate((QuestRecord State, PvfQuestObjectives.Objective Rule) p)
			{
				bool flag = p.Rule is PvfQuestObjectives.Hunt rule && PvfQuestObjectives.Matches(rule, run, monster);
				uint num;
				if (!flag)
				{
					PvfQuestObjectives.Objective item = p.Rule;
					if (!(item is PvfQuestObjectives.ClearMap rule2))
					{
						if (!(item is PvfQuestObjectives.ClearDungeon rule3) || !dungeonCleared)
						{
							goto IL_009c;
						}
						num = PvfQuestObjectives.Advance(rule3, run, p.State.Remaining);
					}
					else
					{
						if (!roomCleared || !PvfQuestObjectives.Matches(rule2, run))
						{
							goto IL_009c;
						}
						num = 0u;
					}
					goto IL_00a9;
				}
				uint num2 = p.State.Remaining - 1;
				goto IL_00ac;
				IL_00a9:
				num2 = num;
				goto IL_00ac;
				IL_00ac:
				uint remaining = num2;
				byte? progressServerGroup = serverGroup.HasValue && chain.CompletionScope(p.State.Id) == QuestCompletionScope.ServerGroupAccount ? serverGroup : null;
				return new SpecialDungeonQuestProgress(owner, new DungeonQuestProgress(p.State.Id, p.State.Remaining, remaining), flag ? eventKey : null, progressServerGroup);
				IL_009c:
				num = p.State.Remaining;
				goto IL_00a9;
			})
			where p.Progress.Remaining < p.Progress.Expected
			select p).ToArray();
	}

	public bool SideRoomCleared(CharacterRecord character, PvfQuestObjectives.Run run, byte? serverGroup = null)
	{
		bool flag = false;
		foreach (var (questRecord, objective) in Active(character, serverGroup))
		{
			if (questRecord.Remaining != 0 && !chain.IsStory(questRecord.Id) && objective is PvfQuestObjectives.ClearMap rule && PvfQuestObjectives.Matches(rule, run))
			{
				flag |= CompleteObjective(character, questRecord.Id, serverGroup);
			}
		}
		return flag;
	}

	public void Clear(CharacterRecord character, PvfQuestObjectives.Run run, byte? serverGroup = null)
	{
		foreach (var (questRecord, objective) in Active(character, serverGroup))
		{
			if (questRecord.Remaining != 0 && objective is PvfQuestObjectives.ClearMap rule && PvfQuestObjectives.Matches(rule, run))
			{
				CompleteObjective(character, questRecord.Id, serverGroup);
			}
		}
	}

	public bool ClearedRooms(CharacterRecord character, PvfQuestObjectives.Run run, int cleared, byte? serverGroup = null)
	{
		bool flag = false;
		foreach (var (questRecord, objective) in Active(character, serverGroup))
		{
			if (questRecord.Remaining != 0 && objective is PvfQuestObjectives.ClearRooms clearRooms && clearRooms.Dungeon == run.Dungeon && (clearRooms.Difficulty == -1 || clearRooms.Difficulty == run.Difficulty) && cleared >= clearRooms.Count)
			{
				flag |= CompleteObjective(character, questRecord.Id, serverGroup);
			}
		}
		return flag;
	}

	public bool Town(CharacterRecord character, PvfQuestObjectives.Placement position, byte? serverGroup = null)
	{
		bool flag = false;
		foreach (var (questRecord, objective) in Active(character, serverGroup))
		{
			if (questRecord.Remaining != 0 && objective is PvfQuestObjectives.TownRange rule && PvfQuestObjectives.Contains(rule, position))
			{
				flag |= CompleteObjective(character, questRecord.Id, serverGroup);
			}
		}
		return flag;
	}

	public QuestMaterialConsumption? Materials(CharacterRecord character, ushort quest)
	{
		PvfQuestObjectives.Objective objective = chain.Objective(quest);
		PvfQuestObjectives.Collect collection = objective as PvfQuestObjectives.Collect;
		if ((object)collection == null)
		{
			return new QuestMaterialConsumption(Array.Empty<QuestItemConsumption>(), new Dictionary<uint, uint>());
		}
		if (inventory == null || (object)characters.Find(character.AccountId, character.Id) == null)
		{
			return null;
		}
		checked
		{
			Dictionary<uint, uint> dictionary = (from n in collection.Items
				where SqliteAccountMaterialStore.Contains(n.Item)
				group n by n.Item).ToDictionary((IGrouping<uint, PvfQuestObjectives.ItemNeed> g) => g.Key, (IGrouping<uint, PvfQuestObjectives.ItemNeed> g) => (uint)((IEnumerable<PvfQuestObjectives.ItemNeed>)g).Sum((Func<PvfQuestObjectives.ItemNeed, long>)((PvfQuestObjectives.ItemNeed n) => n.Count)));
			if (dictionary.Count > 0)
			{
				IReadOnlyDictionary<uint, uint> balances = inventory.SharedMaterials(character);
				if (dictionary.Any((KeyValuePair<uint, uint> n) => n.Value > int.MaxValue || balances.GetValueOrDefault(n.Key) < n.Value))
				{
					return null;
				}
			}
			collection = collection with
			{
				Items = collection.Items.Where((PvfQuestObjectives.ItemNeed n) => !SqliteAccountMaterialStore.Contains(n.Item)).ToArray()
			};
			InventoryItemRecord[] items = inventory.MaterialItems(character).Where(delegate(InventoryItemRecord i)
			{
				if (i.Address.Space != 0 || i.Address.Slot < 9)
				{
					PvfContentRecord pvfContentRecord = inventory.Stackable(i.Item);
					if ((object)pvfContentRecord == null || !Cn115MaterialInventory.CanConsume(i, PvfStackableInventoryRules.Read(pvfContentRecord)) || !SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space))
					{
						return false;
					}
				}
				return collection.Items.Any((PvfQuestObjectives.ItemNeed need) => need.Item == i.Item);
			}).ToArray();
			Dictionary<long, int> quantities = items.ToDictionary((InventoryItemRecord i) => i.Instance, Quantity);
			PvfQuestObjectives.Consumption[] array = PvfQuestObjectives.PlanConsumption(collection, (from i in items
				where quantities[i.Instance] > 0
				select new PvfQuestObjectives.CarriedItem(i.Instance, i.Item, quantities[i.Instance])).ToArray());
			if (array == null)
			{
				return null;
			}
			return new QuestMaterialConsumption(array.Select(delegate(PvfQuestObjectives.Consumption p)
			{
				InventoryItemRecord inventoryItemRecord = items.Single((InventoryItemRecord i) => i.Instance == p.Instance);
				if (p.Count == quantities[p.Instance])
				{
					return new QuestItemConsumption(inventoryItemRecord);
				}
				byte[] array2 = inventoryItemRecord.State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), (uint)(quantities[p.Instance] - p.Count));
				return new QuestItemConsumption(inventoryItemRecord, array2);
			}).ToArray(), dictionary);
		}
		int Quantity(InventoryItemRecord item)
		{
			if ((object)inventory.Rule(item.Item) != null)
			{
				return 1;
			}
			if (item.State.Length != 212 || (object)chain.ItemRuntime?.Stackable(item.Item) == null)
			{
				return 0;
			}
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
			if (num > int.MaxValue)
			{
				return 0;
			}
			return (int)num;
		}
	}

	public static bool AcceptsTrigger(PvfQuestObjectives.Objective? objective, uint value, byte mode)
	{
		if (!(objective is PvfQuestObjectives.DazzlementEvent))
		{
			if (!(objective is PvfQuestObjectives.Question question))
			{
				if (objective is PvfQuestObjectives.Collect { Npc: not null })
				{
					return value == 16 && mode <= 1;
				}
				return value == 0 && mode == 0;
			}
			return value == 0 && ((question.Choices == 0) ? (mode == 0) : (mode < question.Choices));
		}
		return value == 16 && mode == 0;
	}

	public bool Callback(CharacterRecord character, ushort quest, PvfQuestObjectives.Placement? position, PvfQuestObjectives.Run? run, QuestObservedCinematics observedScenes, bool menu, uint value = 0u, byte mode = 0, byte? serverGroup = null)
	{
		QuestRecord questRecord = ActiveRows(character, serverGroup).SingleOrDefault((QuestRecord q) => q.Id == quest);
		if ((((object)questRecord == null) | menu) || !chain.AnswerAllows(character, quest, CompletedRows(character, serverGroup), serverGroup ?? 0) || !AcceptsTrigger(chain.Objective(quest), value, mode))
		{
			return false;
		}
		if (chain.Objective(quest) is PvfQuestObjectives.Question question)
		{
			if (!run.HasValue && position.HasValue)
			{
				PvfQuestObjectives.Placement valueOrDefault = position.GetValueOrDefault();
				int? town = question.Town;
				if (town.HasValue)
				{
					int valueOrDefault2 = town.GetValueOrDefault();
					if (valueOrDefault.Town != valueOrDefault2 || valueOrDefault.Area != question.Area)
					{
						goto IL_0106;
					}
				}
				if (question.Choices <= 0)
				{
					return CompleteObjective(character, quest, serverGroup);
				}
				return serverGroup.HasValue && chain.CompletionScope(quest) == QuestCompletionScope.ServerGroupAccount
					? characters.AnswerGroupQuest(character.AccountId, character.Id, serverGroup.Value, quest, mode)
					: characters.AnswerQuest(character.AccountId, character.Id, quest, mode);
			}
			goto IL_0106;
		}
		if (questRecord.Remaining == 0)
		{
			return true;
		}
		PvfQuestObjectives.Objective objective = chain.Objective(quest);
		if (objective is PvfQuestObjectives.CubeContract)
		{
			// C33 is only a request to re-evaluate: the selected contract and its
			// unexpired account entitlement must already exist in server storage.
			return !run.HasValue && position.HasValue && chain.Supports(quest)
				&& chain.CubeContractActive?.Invoke(character) == true
				&& CompleteObjective(character, quest, serverGroup);
		}
		int num;
		bool flag;
		int num3;
		if (!(objective is PvfQuestObjectives.Accepted))
		{
			if (!(objective is PvfQuestObjectives.MeetNpc))
			{
				if (!(objective is PvfQuestObjectives.TownRange rule))
				{
					if (objective is PvfQuestObjectives.NpcRange npcRange)
					{
						PvfQuestObjectives.DungeonEntrance scenario = npcRange.Scenario;
						if ((object)scenario != null)
						{
							if (run.HasValue)
							{
								PvfQuestObjectives.Run valueOrDefault3 = run.GetValueOrDefault();
								if (scenario.Dungeon == valueOrDefault3.Dungeon)
								{
									num = ((valueOrDefault3.Difficulty == 0) ? 1 : 0);
									goto IL_0266;
								}
							}
							num = 0;
							goto IL_0266;
						}
						int num2;
						if (!run.HasValue && position.HasValue)
						{
							PvfQuestObjectives.Placement valueOrDefault4 = position.GetValueOrDefault();
							num2 = ((chain.TownContext?.Contains(npcRange, valueOrDefault4) ?? false) ? 1 : 0);
						}
						else
						{
							num2 = 0;
						}
						flag = (byte)num2 != 0;
					}
					else
					{
						if (objective is PvfQuestObjectives.Collect collect)
						{
							if (quest is 15366 or 15427 or 15462 && (run.HasValue || !position.HasValue || collect.Npc is not int recipient
								|| chain.TownContext?.CanDeliverLifeGift(recipient, character.Level, position.Value) != true)) return false;
							if (!run.HasValue && position.HasValue)
							{
								goto IL_0312;
							}
							if (run.HasValue)
							{
								PvfQuestObjectives.Run valueOrDefault5 = run.GetValueOrDefault();
								if (collect.Dungeon == valueOrDefault5.Dungeon && (collect.Difficulty == -1 || collect.Difficulty == valueOrDefault5.Difficulty))
								{
									goto IL_0312;
								}
							}
							num3 = 0;
							goto IL_0328;
						}
						if (objective is PvfQuestObjectives.Cinematic { Dungeon: var dungeon } cinematic)
						{
							flag = observedScenes.Matches(quest, cinematic, run);
							if (flag && !dungeon.HasValue)
							{
								flag = !run.HasValue && position.HasValue;
							}
						}
						else
						{
							flag = false;
						}
					}
				}
				else
				{
					int num5;
					if (!run.HasValue && position.HasValue)
					{
						PvfQuestObjectives.Placement valueOrDefault7 = position.GetValueOrDefault();
						num5 = (PvfQuestObjectives.Contains(rule, valueOrDefault7) ? 1 : 0);
					}
					else
					{
						num5 = 0;
					}
					flag = (byte)num5 != 0;
				}
			}
			else
			{
				PvfQuestObjectives.MeetNpc meetNpc = (PvfQuestObjectives.MeetNpc)objective;
				if (!run.HasValue && position.HasValue)
				{
					PvfQuestObjectives.Placement valueOrDefault8 = position.GetValueOrDefault();
					flag = chain.TownContext?.CanTalkToNpc(meetNpc.Npc, valueOrDefault8) ?? false;
				}
				else
				{
					flag = false;
				}
			}
		}
		else
		{
			flag = true;
		}
		goto IL_03a3;
		IL_0312:
		num3 = (((object)Materials(character, quest) != null) ? 1 : 0);
		goto IL_0328;
		IL_0328:
		flag = (byte)num3 != 0;
		goto IL_03a3;
		IL_0266:
		flag = (byte)num != 0;
		goto IL_03a3;
		IL_03a3:
		if (flag)
		{
			return CompleteObjective(character, quest, serverGroup);
		}
		return false;
		IL_0106:
		return false;
	}

	public QuestMaterialRoll[] RollMaterials(CharacterRecord character, PvfQuestObjectives.Run run, int monster, Random random, byte? serverGroup = null)
	{
        var blessing=inventory?.PersistenceStore.ReadQuestDropBlessing(character.AccountId,character.Id);
        bool boosted=blessing?.Supported==true && blessing.Active(Clock.GetUtcNow().ToUnixTimeMilliseconds());
		return (from q in Active(character, serverGroup)
			where q.State.Remaining != 0 && q.Rule is PvfQuestObjectives.Collect
				&& chain.CollectionRunAllowed(q.State.Id, run.Dungeon, run.Difficulty)
			select q).SelectMany<(QuestRecord, PvfQuestObjectives.Objective), QuestMaterialRoll>(((QuestRecord State, PvfQuestObjectives.Objective Rule) q) => from r in chain.MaterialDrops(q.State.Id)
			where PvfQuestMaterialDrops.Matches(r, run, monster) && random.Next(10000) < Cn115QuestDropBlessing.ChanceThreshold(r.Chance,boosted)
			select new QuestMaterialRoll(q.State.Id, r with
			{
				Count = (DevilContracts?.QuestMaterialCount(character.AccountId, character.Id, r.Count, random) ?? r.Count)
			})).ToArray();
	}

	public QuestMaterialPlan? PlanMaterials(CharacterRecord character, IReadOnlyList<QuestMaterialRoll> rolls, byte? serverGroup = null)
	{
		if (rolls.Count == 0 || inventory == null || chain.ItemRuntime == null)
		{
			return null;
		}
		// This is the persistence CAS snapshot, not the client-visible projection.
		// Items() hides expired name tags that still exist in character_item; using
		// that filtered view makes every reward retry fail the full-row comparison.
		IReadOnlyList<InventoryItemRecord> readOnlyList = inventory.PersistenceStore.List(character.AccountId, character.Id);
		IReadOnlyList<QuestRecord> active = ActiveRows(character, serverGroup);
		IReadOnlyList<QuestRecord> questSnapshot = characters.PersistedQuestRows(character.AccountId, character.Id);
		Dictionary<uint, long> dictionary = (from i in readOnlyList
			where i.Address.Space == 0 && i.Address.Slot >= 9 && i.State.Length == 212 && (object)chain.ItemRuntime.Stackable(i.Item) != null
			group i by i.Item).ToDictionary((IGrouping<uint, InventoryItemRecord> g) => g.Key, (IGrouping<uint, InventoryItemRecord> g) => g.Sum((InventoryItemRecord i) => BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6))));
		Dictionary<uint, uint> dictionary2 = new Dictionary<uint, uint>();
		foreach (QuestMaterialRoll item in rolls.Where((QuestMaterialRoll r) => active.Any((QuestRecord q) => q.Id == r.Quest && q.Remaining != 0)))
		{
			QuestMaterialDrop rule = item.Rule;
			uint num = (uint)Math.Min(rule.Count, Math.Max(0L, rule.Limit - dictionary.GetValueOrDefault(rule.Item)));
			if (num != 0)
			{
				dictionary[rule.Item] = dictionary.GetValueOrDefault(rule.Item) + num;
				dictionary2[rule.Item] = checked(dictionary2.GetValueOrDefault(rule.Item) + num);
			}
		}
		Cn115StackGrantPlanner.Plan plan = chain.ItemRuntime.Plan(readOnlyList, dictionary2.Select((KeyValuePair<uint, uint> p) => (Key: p.Key, Value: p.Value)).ToArray(), null, null, null, allowQuestItems: true);
		return new QuestMaterialPlan(readOnlyList, questSnapshot, plan ?? new Cn115StackGrantPlanner.Plan(Array.Empty<CashShopDelivery>(), Array.Empty<InventoryStackUpdate>()), (object)plan == null);
	}

	public bool RefreshCollections(CharacterRecord character, byte? serverGroup = null)
	{
		bool flag = false;
		foreach (var (questRecord, objective) in Active(character, serverGroup))
		{
			if (questRecord.Remaining != 0 && objective is PvfQuestObjectives.Collect { Npc: null } && (object)Materials(character, questRecord.Id) != null)
			{
				flag |= CompleteObjective(character, questRecord.Id, serverGroup);
			}
		}
		return flag;
	}
}
