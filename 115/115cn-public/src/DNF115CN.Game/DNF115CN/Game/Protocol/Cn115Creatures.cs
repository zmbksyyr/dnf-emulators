using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Creatures(SqliteCreatureStore store, Cn115Inventory inventory, PvfCreatureGrowthCatalog catalog, Cn115BootstrapOptions options)
{
	private sealed class SessionClock
	{
		public long Character;

		public string Key = "";

		public long LastObserved;
	}

	private readonly ConditionalWeakTable<GameConnectionState, SessionClock> clocks = new ConditionalWeakTable<GameConnectionState, SessionClock>();

	public TimeProvider Clock { get; set; } = TimeProvider.System;

	public IReadOnlyDictionary<long, CreatureState> States(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items)
	{
		List<CreatureIdentity> list = new List<CreatureIdentity>();
		foreach (InventoryItemRecord item in items)
		{
			if (inventory.Rule(item.Item)?.Type != "[creature]")
			{
				continue;
			}
			PvfCreatureGrowthCatalog.Rule? rule = catalog.Find(item.Item);
			if ((object?)rule != null && !rule.Egg)
			{
				list.Add(new CreatureIdentity(item.Instance, item.Item, rule.InitialExperience));
			}
		}
		return store.Ensure(character.AccountId, character.Id, list);
	}

	/// <summary>后台预热随从目录缓存，避免第一次 tick 在派发线程上现算。</summary>
	public void Warm(IEnumerable<uint> itemIds)
	{
		foreach (uint itemId in itemIds)
		{
			try
			{
				if (inventory.Rule(itemId)?.Type == "[creature]")
				{
					catalog.Find(itemId);
				}
			}
			catch (Exception)
			{
			}
		}
	}

	public bool Hatched(uint item)
	{
		PvfCreatureGrowthCatalog.Rule rule = catalog.Find(item);
		if ((object)rule != null)
		{
			return !rule.Egg;
		}
		return false;
	}

	public byte WornLevel(CharacterRecord character)
	{
		InventoryItemRecord attributes = Cn115EquipmentSlots.SelectCreature(inventory.Items(character)).Attributes;
		if ((object)attributes == null || !Hatched(attributes.Item))
		{
			return 0;
		}
		return Entry(States(character, new _003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(attributes))[attributes.Instance]).Level;
	}

	public InventoryItemRecord[] Project(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items)
	{
		IReadOnlyDictionary<long, CreatureState> states = States(character, items);
		return items.Select((InventoryItemRecord i) => (!states.TryGetValue(i.Instance, out CreatureState value)) ? i : i with
		{
			State = CreatureGrowthCn115.ProjectCore(i.State, value.Key)
		}).ToArray();
	}

	private CreatureGrowthCn115.Entry Entry(CreatureState state)
	{
		PvfCreatureGrowthCatalog.Rule rule = catalog.Find(state.Item) ?? throw new InvalidDataException("Missing creature rule");
		return new CreatureGrowthCn115.Entry(state.Key, state.Satiety, state.Experience, catalog.Level(state.Experience, rule), (state.Name.Length == 0) ? rule.DefaultName : state.Name, options.CreatureListOpaqueTail);
	}

	public byte[] WorldAppearance(CharacterRecord character, byte[] tail)
	{
		Cn115EquipmentSlots.CreatureSelection creatureSelection = Cn115EquipmentSlots.SelectCreature(inventory.Items(character));
		InventoryItemRecord attributes = creatureSelection.Attributes;
		if ((object)attributes == null || !Hatched(attributes.Item))
		{
			return CreatureWorldCn115.Apply(tail, 0u, default);
		}
		CreatureState state = States(character, new _003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(attributes))[attributes.Instance];
		InventoryItemRecord appearance = creatureSelection.Appearance;
		uint item = (((object)appearance != null && Hatched(appearance.Item)) ? appearance.Item : attributes.Item);
		return CreatureWorldCn115.Apply(tail, item, Entry(state).Name);
	}

    // Legacy settlement entry intentionally awards nothing; fatigue commits own this reward now.
    public CreatureExperienceGrant? Prepare(CharacterRecord character, QuestAdventureState run) => null;

    public CreatureExperienceGrant? PrepareFatigue(CharacterRecord character, uint amount) =>
        Cn110CreatureFatigue.Prepare(store, inventory, catalog, character, amount, Clock.GetUtcNow());

	public async Task SendListAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		IReadOnlyList<InventoryItemRecord> items = inventory.Items(character);
		CreatureGrowthCn115.Entry[] source = States(character, items).Values.OrderBy((CreatureState s) => s.Key).Select(Entry).ToArray();
		foreach (CreatureGrowthCn115.Entry[] item in source.Chunk(255))
		{
			await Send(connection, 105, CreatureGrowthCn115.List(item), ct);
		}
	}

	public async Task SendGrowthAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 26) && Hatched(i.Item));
		if ((object)inventoryItemRecord != null)
		{
			await Send(connection, 102, CreatureGrowthCn115.Growth(Entry(States(character, new _003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(inventoryItemRecord))[inventoryItemRecord.Instance])), ct);
		}
	}

	private static Task Send(GameConnectionState c, ushort op, byte[] body, CancellationToken ct)
	{
		return c.Sink.SendAsync(GamePacketCn115.Seal(0, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, body, encrypt: true)), "CN115 saved creature growth", ct);
	}

	public InventoryUseResult Feed(CharacterRecord character, SqliteInventoryStore items, PvfContentRecord script, InventoryItemRecord source, StackableUseCn115.Request request, string key, byte[] identity, DateTimeOffset now)
	{
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
		if (rule.Type != "[feed]" || request.Space != 7 || source.Address != new ItemAddress(7, request.Slot) || request.Item != source.Item || source.State.Length != 212 || !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), request.Slot, options) || Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire) || rule.UnhandledSections.Any((string s) =>
		{
			bool flag = ((s == "[creature minimum level]" || s == "[int data]") ? true : false);
			return !flag;
		}) || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character))))
		{
			throw new InvalidDataException("Unsupported creature food or source");
		}
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 26) && Hatched(i.Item)) ?? throw new InvalidDataException("No equipped creature to feed");
		CreatureState creatureState = States(character, new _003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(inventoryItemRecord))[inventoryItemRecord.Instance];
		int num = (script.Sections.TryGetProperty("[creature minimum level]", out var value) ? value[0][0].GetInt32() : 0);
		if (num < 0 || catalog.Level(creatureState.Experience, catalog.Find(inventoryItemRecord.Item)) < num || creatureState.Satiety >= 100)
		{
			throw new InvalidDataException("Creature food has no eligible hungry target");
		}
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
		byte[] array = num2 switch
		{
			0u => throw new InvalidDataException("Empty creature food"), 
			1u => null, 
			_ => source.State.ToArray(), 
		};
		if (array != null)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num2 - 1);
		}
		long num3 = now.ToUnixTimeMilliseconds();
		long accountId = character.AccountId;
		long id = character.Id;
		InventoryGrant[] rewards = Array.Empty<InventoryGrant>();
		byte[] response = StackableUseCn115.BuildSuccess(request);
		int? cooldownGroup = rule.CooldownGroup;
		string key2;
		if (cooldownGroup.HasValue)
		{
			int valueOrDefault = cooldownGroup.GetValueOrDefault();
			key2 = $"group:{valueOrDefault}";
		}
		else
		{
			key2 = $"item:{source.Item}";
		}
		return items.UseOnce(accountId, id, key, identity, source, array, rewards, response, null, new InventoryUseCooldown(key2, num3, checked(num3 + rule.CooldownMilliseconds)), null, 0L, null, null, null, null, null, null, null, null, null, null, null, null, null, new CreatureSatietyChange(inventoryItemRecord.Instance, inventoryItemRecord.Item, creatureState.Satiety, 100), null, null, 0) ?? throw new InvalidDataException("Creature food state changed or is on cooldown");
	}

	public bool? TryHatchOnEquip(CharacterRecord character, ItemMoveCn115.Request request, IReadOnlyList<InventoryItemRecord> owned, string? operationKey)
	{
		if (request.AppearanceFlag != 0 || request.Count > 1 || request.Bag != 7 || request.OtherBag != 3 || request.OtherSlot != 26)
		{
			return null;
		}
		PvfCreatureGrowthCatalog.Rule rule = catalog.Find(request.Item);
		if ((object)rule == null || !rule.Egg)
		{
			return null;
		}
		InventoryItemRecord inventoryItemRecord = owned.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(7, request.Slot));
		InventoryItemRecord inventoryItemRecord2 = owned.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 26));
		if ((object)inventoryItemRecord != null && inventoryItemRecord.Item == request.Item && (inventoryItemRecord2?.Item ?? 0) == request.OtherItem && inventoryItemRecord.State.Length == 212 && inventoryItemRecord.Sockets.Length == 0 && inventoryItemRecord.Auxiliary.Length == 0)
		{
			byte[] fusion = inventoryItemRecord.Fusion;
			if ((fusion == null || fusion.Length <= 0) && inventory.CanPlace(character, inventoryItemRecord, inventoryItemRecord.Address))
			{
				PvfCreatureGrowthCatalog.Rule rule2 = catalog.Find(rule.Output);
				if ((object)rule2 != null && !rule2.Egg && (inventory.ItemsNeverExpire || !Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, null, Clock.GetUtcNow(), permanent: false)))
				{
					byte[] array = inventoryItemRecord.State.ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), rule2.Item);
					InventoryItemRecord item = inventoryItemRecord with
					{
						Item = rule2.Item,
						State = array
					};
					if (!inventory.CanPlace(character, item, new ItemAddress(3, 26)) || ((object)inventoryItemRecord2 != null && !inventory.CanPlace(character, inventoryItemRecord2, inventoryItemRecord.Address)))
					{
						return false;
					}
					return store.HatchAndEquip(character.AccountId, character.Id, operationKey ?? $"hatch-equip:{inventoryItemRecord.Instance}", ItemMoveCn115.BuildRequest(request), inventoryItemRecord, rule2.Item, array, rule2.InitialExperience, inventoryItemRecord2);
				}
			}
		}
		return false;
	}

	public async Task TickAsync(GameConnectionState connection, ICharacterStore characters, CancellationToken ct)
	{
		if (connection.Session.State == SessionState.CharacterSelected)
		{
			long? accountId = connection.Session.AccountId;
			if (accountId.HasValue)
			{
				long valueOrDefault = accountId.GetValueOrDefault();
				accountId = connection.Session.SelectedCharacterId;
				if (accountId.HasValue)
				{
					long valueOrDefault2 = accountId.GetValueOrDefault();
					CharacterRecord characterRecord = characters.Find(valueOrDefault, valueOrDefault2);
					if ((object)characterRecord != null)
					{
						long num = Clock.GetUtcNow().ToUnixTimeSeconds();
						SessionClock orCreateValue = clocks.GetOrCreateValue(connection);
						if (orCreateValue.Character != valueOrDefault2)
						{
							string text = Guid.NewGuid().ToString("N");
							if (store.BeginSession(valueOrDefault, valueOrDefault2, text, num))
							{
								orCreateValue.Character = valueOrDefault2;
								orCreateValue.Key = text;
								orCreateValue.LastObserved = num;
							}
						}
						else
						{
							if (num <= orCreateValue.LastObserved)
							{
								return;
							}
							IReadOnlyList<InventoryItemRecord> source = inventory.Items(characterRecord);
							List<InventoryItemRecord> hatchables = new List<InventoryItemRecord>();
							foreach (InventoryItemRecord candidate in source)
							{
								byte space = candidate.Address.Space;
								if (space != 3 && space != 7)
								{
									continue;
								}
								if (inventory.Rule(candidate.Item)?.Type != "[creature]")
								{
									continue;
								}
								if (Hatched(candidate.Item))
								{
									hatchables.Add(candidate);
								}
							}
							InventoryItemRecord[] array = hatchables.ToArray();
							IReadOnlyDictionary<long, CreatureState> states = States(characterRecord, array);
							InventoryItemRecord worn = array.SingleOrDefault((InventoryItemRecord p) => p.Address == new ItemAddress(3, 26));
                            await Cn110CreatureFatigue.ObserveAsync(connection, characterRecord, worn,
                                worn == null ? null : states.GetValueOrDefault(worn.Instance), this, ct);
							Dictionary<long, InventoryItemRecord> foodRows = source.Where((InventoryItemRecord i) =>
							{
								if (i.Address.Space == 7)
								{
									short slot = i.Address.Slot;
									if (slot >= 376)
									{
										return slot <= 431;
									}
									return false;
								}
								return false;
							}).Where((InventoryItemRecord i) =>
							{
								PvfContentRecord pvfContentRecord = inventory.Stackable(i.Item);
								if ((object)pvfContentRecord == null)
								{
									return false;
								}
								PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, inventory.ItemsNeverExpire);
								int num2 = (pvfContentRecord.Sections.TryGetProperty("[creature minimum level]", out var value) ? value[0][0].GetInt32() : 0);
								return (object)worn != null && num2 >= 0 && catalog.Level(states[worn.Instance].Experience, catalog.Find(worn.Item)) >= num2 && rule.Type == "[feed]" && !rule.UnhandledSections.Any((string s) =>
								{
									bool flag = ((s == "[creature minimum level]" || s == "[int data]") ? true : false);
									return !flag;
								}) && !Cn115ItemExpiration.IsExpired(i.State, rule.ExpirationLocal, Clock.GetUtcNow(), inventory.ItemsNeverExpire);
							}).ToDictionary((InventoryItemRecord i) => i.Instance);
							SqliteCreatureStore sqliteCreatureStore = store;
							string key = orCreateValue.Key;
							QuestAdventureState questAdventure = connection.QuestAdventure;
							CreatureLoyaltyResult creatureLoyaltyResult = sqliteCreatureStore.Advance(valueOrDefault, valueOrDefault2, key, num, questAdventure != null && questAdventure.Loaded && !questAdventure.Settled, array.Select((InventoryItemRecord p) => p.Item).ToHashSet(), foodRows);
							orCreateValue.LastObserved = num;
							if (creatureLoyaltyResult.Accepted)
							{
								if (creatureLoyaltyResult.Fed)
								{
									await inventory.SendBagsAsync(connection, characterRecord, ct);
								}
								else if (creatureLoyaltyResult.Changed)
								{
									await SendListAsync(connection, characterRecord, ct);
								}
							}
						}
						return;
					}
				}
			}
		}
		clocks.Remove(connection);
	}
}
