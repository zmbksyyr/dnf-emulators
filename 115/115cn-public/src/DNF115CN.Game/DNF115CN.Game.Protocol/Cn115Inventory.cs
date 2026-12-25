using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Inventory(SqliteInventoryStore store, PvfContentStore content, Cn115BootstrapOptions options, PvfAvatarAbilityCatalog? avatarAbilities = null, Cn115Premiums? premiums = null, PvfContentStore? stackables = null, PvfFameCatalog? fameCatalog = null, TimeProvider? time = null)
{
	public sealed record GroundPickup(Cn115StackGrantPlanner.Plan Plan, short Slot);

	private readonly ConcurrentDictionary<uint, PvfEquipmentRules.Rule> _rules = new ConcurrentDictionary<uint, PvfEquipmentRules.Rule>();

	private readonly ConcurrentDictionary<uint, bool> _clones = new ConcurrentDictionary<uint, bool>();

	private readonly ConcurrentDictionary<uint, uint> _fame = new ConcurrentDictionary<uint, uint>();

	public Cn115Skills? Skills { get; set; }

	public Cn115ArtifactAvatars? ArtifactAvatars { get; set; }

	public Cn115Disguises? Disguises { get; set; }

	public Cn115RosterUnlocks? RosterUnlocks { get; set; }

	public Cn115BlackDiamond? BlackDiamond { get; set; }

	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; set; }

	public Func<CharacterRecord, uint>? ExplorerLevel { get; set; }

	public PvfMagicSealCatalog? MagicSeals { get; set; }

	public Cn115EquipmentArmory Armory { get; } = new Cn115EquipmentArmory(store, options);

	public Cn115OptionCollection? OptionCollection { get; set; }

	public PvfOptionSystemsCatalog? OptionSystems { get; set; }

	public PvfSoleEquipmentCatalog? SoleEquipment { get; set; }

	public Cn115KnightShields? KnightShields { get; set; }

	public Cn115NpcFavor? NpcFavor { get; set; }

	public Cn115CubeContract? CubeContract { get; set; }

	public Cn115Creatures? Creatures { get; set; }

	public Cn115OathSelection? OathSelection { get; set; }

	public Cn115BuffSwap? BuffSwap { get; set; }

	public Cn115EmblemUpgrade? EmblemUpgrade { get; set; }

	public bool AccountCommonItemsEnabled { get; set; }

	public bool ItemsNeverExpire => options.LocalPermanentItems;

	public PvfDevilContractCatalog? DevilContracts { get; set; }

	public PvfWeiyangOddCatalog? WeiyangOdds { get; set; }

	private static bool IsQuickSlot(ItemAddress address)
	{
		if (address.Space == 0)
		{
			short slot = address.Slot;
			if (slot >= 3)
			{
				return slot <= 8;
			}
			return false;
		}
		return false;
	}

	public bool ChangesQuickCharm(ItemMoveCn115.Request move)
	{
		if (IsQuickSlot(new ItemAddress(move.Bag, move.Slot)) || IsQuickSlot(new ItemAddress(move.OtherBag, move.OtherSlot)))
		{
			if (!(Rule(move.Item)?.Type == "[charm]"))
			{
				return Rule(move.OtherItem)?.Type == "[charm]";
			}
			return true;
		}
		return false;
	}

	public bool EnsureCharmSlots(CharacterRecord character)
	{
		IReadOnlyList<InventoryItemRecord> source = Items(character);
		InventoryItemRecord[] array = source.Where((InventoryItemRecord i) => i.Address.Space == 0 && i.Address.Slot >= options.ShopConsumableFirstSlot && i.Address.Slot <= options.ShopConsumableLastSlot && i.State.Length == 212 && Rule(i.Item)?.Type == "[charm]").ToArray();
		HashSet<short> occupied = (from i in source
			where i.Address.Space == 0
			select i.Address.Slot).ToHashSet();
		int[] empty = (from s in Enumerable.Range(9, options.EquipmentBagLastSlot - 9 + 1)
			where !occupied.Contains((short)s)
			select s).Take(array.Length).ToArray();
		if (empty.Length == array.Length)
		{
			if (array.Length != 0)
			{
				return store.Relocate(character.AccountId, character.Id, array.Select((InventoryItemRecord item, int i) => (item: item, new ItemAddress(0, (short)empty[i]))).ToArray());
			}
			return true;
		}
		return false;
	}

	public IReadOnlyList<InventoryItemRecord> MaterialItems(CharacterRecord character)
	{
		if (!AccountCommonItemsEnabled)
		{
			return Items(character);
		}
		return store.ListWithAccountCommonItems(character.AccountId, character.Id);
	}

	public bool EnsureAccountCommonItems(CharacterRecord character)
	{
		if (!AccountCommonItemsEnabled || stackables == null)
		{
			return true;
		}
		foreach (IGrouping<byte, InventoryItemRecord> item in from i in Items(character).Where((InventoryItemRecord i) =>
			{
				if (i.Address.Space == 0 && i.Address.Slot >= 3 && i.State.Length == 212 && i.Sockets.Length == 0 && i.Auxiliary.Length == 0 && i.AvatarSuffix == 0)
				{
					byte[] fusion = i.Fusion;
					if (fusion == null || fusion.Length <= 0)
					{
						PvfContentRecord pvfContentRecord = stackables.FindStackable(i.Item);
						if ((object)pvfContentRecord != null && (pvfContentRecord.Sections.TryGetProperty("[stack in account common item inventory]", out var value) || pvfContentRecord.Sections.TryGetProperty("[stack in account inventory]", out value)))
						{
							PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
							if (!rule.AccountCommon)
							{
								return rule.AccountInventory;
							}
							return true;
						}
					}
				}
				return false;
			}).ToArray()
			group i by (byte)((!PvfStackableInventoryRules.Read(stackables.FindStackable(i.Item)).AccountInventory) ? 45 : 44))
		{
			if (!store.ImportAccountCommonItems(character.AccountId, character.Id, item.ToArray(), item.Key))
			{
				return false;
			}
		}
		return true;
	}

	public PvfContentRecord? Equipment(uint item)
	{
		return content.FindEquipment(item);
	}

	public PvfContentRecord? Stackable(uint item)
	{
		return stackables?.FindStackable(item);
	}

	public uint Fame(CharacterRecord character)
	{
		PvfEquipmentRules.Rule rule2 = default;
		ulong num = 0uL;
		ulong num2 = 0uL;
		foreach (InventoryItemRecord item in Items(character).Where((InventoryItemRecord i) =>
		{
			bool flag3 = i.Address.Space == 3;
			if (flag3)
			{
				short slot = i.Address.Slot;
				bool flag4 = ((slot == 11 || slot == 33) ? true : false);
				flag3 = !flag4;
			}
			return flag3 || (IsQuickSlot(i.Address) && Rule(i.Item)?.Type == "[charm]");
		}))
		{
			PvfContentRecord source = content.FindEquipment(item.Item);
			if ((object)source == null)
			{
				continue;
			}
			ulong num3 = _fame.GetOrAdd(item.Item, (uint _) => PvfFameCatalog.BaseValue(source, fameCatalog));
			num3 += UpgradeFame(item, source);
			PvfSoleEquipmentCatalog.Rule rule = SoleEquipment?.Find(item.Item);
			if ((object)rule != null && item.State.Length == 212)
			{
				num3 += rule.Fame[Math.Min(SoleEquipmentCn115.Quality(item.State), rule.Maximum)];
			}
			PvfOptionSystemsCatalog optionSystems = OptionSystems;
			bool flag = optionSystems != null;
			bool flag2;
			if (flag)
			{
				rule2 = Rule(item.Item);
				if ((object)rule2 != null)
				{
					int minimumLevel = rule2.MinimumLevel;
					if (minimumLevel == 105 || minimumLevel == 110)
					{
						flag2 = true;
						goto IL_0132;
					}
				}
				flag2 = false;
				goto IL_0132;
			}
			goto IL_0136;
			IL_0136:
			if (flag && item.State.Length == 212)
			{
				num3 += optionSystems.Fame(rule2.MinimumLevel, EquipmentOptionStateCn115.Experience(item.State));
			}
			PvfEquipmentRules.Rule rule3 = Rule(item.Item);
			if ((object)rule3 != null && rule3.Type == "[charm]")
			{
				string text = JobToken(character);
				if (text != null && PvfEquipmentRules.MeetsBaseRequirements(rule3, character.Level, text, "[charm]"))
				{
					num2 = Math.Max(num2, num3);
				}
			}
			else
			{
				num += num3;
			}
			continue;
			IL_0132:
			flag = flag2;
			goto IL_0136;
		}
		return (uint)Math.Min(num + num2, 4294967295uL);
	}

	private uint UpgradeFame(InventoryItemRecord item, PvfContentRecord source)
	{
		if (!options.UpgradeFame.Enabled || item.State.Length != 212)
		{
			return 0u;
		}
		PvfEquipmentRules.Rule rule = Rule(item.Item);
		if ((object)rule == null || Shape(item.Item) != TownEquipmentCn115.Shape.Ordinary)
		{
			return 0u;
		}
		EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(item.State);
		Cn115UpgradeFameOptions upgradeFame = options.UpgradeFame;
		int minimumLevel = rule.MinimumLevel;
		string type = rule.Type;
		byte reinforcement = state.Reinforcement;
		byte amplifyType = state.AmplifyType;
		uint val = PvfFameCatalog.UpgradeValue(upgradeFame, minimumLevel, type, reinforcement, amplifyType >= 1 && amplifyType <= 4);
		uint val2 = ((!source.Sections.TryGetProperty("[fame value exclusion]", out var _) && PvfForgingCatalog.AllowsWeapon(source)) ? (fameCatalog?.ForgingValue(options.UpgradeFame, rule.MinimumLevel, rule.Type, EquipmentForgingCn115.Read(item.State)) ?? 0) : 0u);
		return Math.Max(val, val2);
	}

	public bool IsClone(uint id)
	{
		return _clones.GetOrAdd(id, (uint item) =>
		{
			PvfContentRecord? pvfContentRecord = content.FindEquipment(item);
			JsonElement value;
			return (object)pvfContentRecord != null && pvfContentRecord.Sections.TryGetProperty("[item category]", out value) && value.EnumerateArray().Any((JsonElement group) => group.EnumerateArray().Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == "clear avatar"));
		});
	}

	public PvfEquipmentRules.Rule? Rule(uint id)
	{
		if (_rules.TryGetValue(id, out PvfEquipmentRules.Rule value))
		{
			return value;
		}
		PvfContentRecord pvfContentRecord = content.FindEquipment(id);
		PvfEquipmentRules.Rule rule = (((object)pvfContentRecord == null) ? null : PvfEquipmentRules.Read(pvfContentRecord));
		if ((object)rule != null)
		{
			_rules.TryAdd(id, rule);
		}
		return rule;
	}

	public TownEquipmentCn115.Shape Shape(uint id)
	{
		string text = Rule(id)?.Type ?? throw new InvalidDataException($"Unsupported equipment rules: {id}");
		if (!text.EndsWith(" avatar]", StringComparison.Ordinal))
		{
			if (!(text == "[creature]"))
			{
				return TownEquipmentCn115.Shape.Ordinary;
			}
			return TownEquipmentCn115.Shape.Creature;
		}
		return TownEquipmentCn115.Shape.Avatar;
	}

	public IReadOnlyList<InventoryItemRecord> Items(CharacterRecord character)
	{
		return (from i in store.List(character.AccountId, character.Id)
			where !IsExpiredNameTag(i)
			select i).ToArray();
	}

	public IReadOnlyDictionary<uint, uint> SharedMaterials(CharacterRecord character)
	{
		return store.SharedMaterials(character.AccountId);
	}

	public ushort Expansion(CharacterRecord character)
	{
		return store.Expansion(character.AccountId, character.Id);
	}

	public void EnsureEquipmentOptions(CharacterRecord character)
	{
		List<InventoryStateUpdate> list = new List<InventoryStateUpdate>();
		foreach (InventoryItemRecord item in Items(character))
		{
			if (item.State.Length == 212 && (object)Rule(item.Item) != null)
			{
				byte[] array = PvfEquipmentOptions.Default.FillMissing(item.Item, item.State);
				if (!((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)item.State))
				{
					list.Add(new InventoryStateUpdate(item.Instance, item.State, array));
				}
			}
		}
		if (list.Count != 0 && !store.UpdateStates(character.AccountId, character.Id, list))
		{
			throw new InvalidOperationException("Inventory changed during equipment option initialization");
		}
	}

	public bool EnsureEmblemSlots(CharacterRecord character)
	{
		if (stackables == null)
		{
			return true;
		}
		IReadOnlyList<InventoryItemRecord> source = Items(character);
		List<InventoryItemRecord> list = new List<InventoryItemRecord>();
		foreach (InventoryItemRecord item in source.Where((InventoryItemRecord i) => i.Address.Space == 0 && i.Address.Slot >= 3 && !IsQuickSlot(i.Address) && (i.Address.Slot < 289 || i.Address.Slot > options.ShopEmblemLastSlot)))
		{
			if (item.State.Length != 212)
			{
				continue;
			}
			PvfContentRecord pvfContentRecord = stackables.FindStackable(item.Item);
			if ((object)pvfContentRecord == null)
			{
				continue;
			}
			try
			{
				if (PvfStackableInventoryRules.Read(pvfContentRecord).Type == "[avatar emblem]")
				{
					list.Add(item);
				}
			}
			catch (InvalidDataException)
			{
			}
		}
		HashSet<short> occupied = (from i in source
			where i.Address.Space == 0
			select i.Address.Slot).ToHashSet();
		int[] empty = (from i in Enumerable.Range(289, options.ShopEmblemLastSlot - 289 + 1)
			where !occupied.Contains((short)i)
			select i).Take(list.Count).ToArray();
		if (empty.Length != list.Count)
		{
			return false;
		}
		if (list.Count != 0)
		{
			return store.Relocate(character.AccountId, character.Id, list.Select((InventoryItemRecord item, int index) => (item: item, new ItemAddress(0, (short)empty[index]))).ToArray());
		}
		return true;
	}

	public void EnsureFixedExpirations(CharacterRecord character)
	{
		if (stackables == null)
		{
			return;
		}
		List<InventoryStateUpdate> list = new List<InventoryStateUpdate>();
		List<InventoryStateUpdate> list2 = new List<InventoryStateUpdate>();
		foreach (InventoryItemRecord item in AccountCommonItemsEnabled ? MaterialItems(character) : Items(character))
		{
			byte space = item.Address.Space;
			bool flag = ((space == 0 || space == 7 || (uint)(space - 44) <= 1u) ? true : false);
			if (!flag || item.State.Length != 212 || (!ItemsNeverExpire && BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(56)) != 0))
			{
				continue;
			}
			PvfContentRecord pvfContentRecord = stackables.FindStackable(item.Item);
			if ((object)pvfContentRecord == null)
			{
				continue;
			}
			PvfDevilContractCatalog? devilContracts = DevilContracts;
			if (devilContracts != null && devilContracts.QuestHelpers.Contains(item.Item))
			{
				continue;
			}
			byte[] array = item.State.ToArray();
			try
			{
				PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
				if (!SqliteAccountCommonItemStore.IsAccountSpace(item.Address.Space) || Cn115MaterialInventory.CanConsume(item, rule))
				{
					DateTime? localExpiration = rule.ExpirationLocal ?? (rule.MonthlyDeletion ? new DateTime?(Cn115ItemExpiration.NextMonthlyDeletion((time ?? TimeProvider.System).GetUtcNow().ToOffset(TimeSpan.FromHours(8)).DateTime)) : ((DateTime?)null));
					if (ItemsNeverExpire ? Cn115ItemExpiration.MarkPermanent(array, localExpiration.HasValue) : Cn115ItemExpiration.FillMissing(array, localExpiration))
					{
						(SqliteAccountCommonItemStore.IsAccountSpace(item.Address.Space) ? list2 : list).Add(new InventoryStateUpdate(item.Instance, item.State, array));
					}
				}
			}
			catch (InvalidDataException)
			{
			}
		}
		if (list.Count != 0 && !store.UpdateStates(character.AccountId, character.Id, list))
		{
			throw new InvalidOperationException("Inventory changed during expiration repair; retry the snapshot");
		}
		if (list2.Count == 0 || store.UpdateAccountCommonStates(character.AccountId, character.Id, list2))
		{
			return;
		}
		throw new InvalidOperationException("Common inventory changed during expiration repair; retry the snapshot");
	}

	public bool ApplyOrdinaryReward(CharacterRecord character, string key, uint experience, byte level, uint gold, InventoryGrant? item = null, AdventureCheckpoint? adventure = null, QuestMaterialPlan? materials = null)
	{
		return store.ApplyDungeonReward(character.AccountId, character.Id, key, character.Experience, experience, level, gold, item, materials?.Grant.NewItems, materials?.Grant.Updates, adventure, materials?.Inventory, materials?.Quests);
	}

	public InventoryGrant? PlanDroppedEquipment(CharacterRecord character, byte[] core)
	{
		if (core.Length != 212)
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2));
		PvfEquipmentRules.Rule rule = Rule(num);
		if ((object)rule == null || rule.Type == "[odd]" || Shape(num) != TownEquipmentCn115.Shape.Ordinary)
		{
			return null;
		}
		HashSet<short> hashSet = (from i in Items(character)
			where i.Address.Space == 0
			select i.Address.Slot).ToHashSet();
		short num2 = 9;
		int equipmentBagLastSlot = options.EquipmentBagLastSlot;
		while (num2 <= equipmentBagLastSlot && hashSet.Contains(num2))
		{
			num2++;
		}
		if (num2 <= equipmentBagLastSlot)
		{
			return new InventoryGrant(num, new ItemAddress(0, num2), PvfEquipmentOptions.Default.FillMissing(num, core));
		}
		return null;
	}

	public bool ApplyCardReward(CharacterRecord character, string key, uint gold, uint price, Cn115StackGrantPlanner.Plan plan, IReadOnlyList<InventoryItemRecord> expected, DevilContractUse? devilUse = null)
	{
		return store.ApplyDungeonReward(character.AccountId, character.Id, key, character.Experience, 0u, character.Level, gold, null, plan.NewItems, plan.Updates, null, expected, null, price, devilUse);
	}

	public byte[] NewGroundState(uint item, uint count, Random? random = null)
	{
		if (count == 0)
		{
			throw new ArgumentOutOfRangeException("count");
		}
		if ((object)Rule(item) != null)
		{
			if (count != 1)
			{
				throw new InvalidDataException("Equipment ground instances cannot stack");
			}
			if (random != null)
			{
				return NewItemState(item, 46242u, (byte[] core) => PvfEquipmentOptions.Default.FillMissing(item, core, random));
			}
			return NewItemState(item, 46242u);
		}
		if ((object)stackables?.FindStackable(item) == null)
		{
			throw new InvalidDataException($"Missing ground material {item}");
		}
		byte[] array = new byte[212];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), item);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), count);
		return array;
	}

	public GroundPickup? PlanGroundPickup(CharacterRecord character, byte[] core)
	{
		if (core.Length != 212)
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2));
		if ((object)Rule(num) != null)
		{
			Cn115StackGrantPlanner.Plan plan = new Cn115ShopInventory(stackables ?? content, this, options).Plan(Items(character), new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num, 1u)), null, new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(new MailAttachment(num, 1u, core, Array.Empty<byte>(), Array.Empty<byte>())));
			CashShopDelivery cashShopDelivery = plan?.NewItems.SingleOrDefault();
			if ((object)cashShopDelivery != null)
			{
				return new GroundPickup(plan, cashShopDelivery.Address.Slot);
			}
			return null;
		}
		PvfContentRecord pvfContentRecord = stackables?.FindStackable(num);
		if ((object)pvfContentRecord == null)
		{
			return null;
		}
		if (PvfStackableInventoryRules.Read(pvfContentRecord).Type == "[compass]")
		{
			Cn115StackGrantPlanner.Plan plan2 = new Cn115ShopInventory(stackables, this, options).Plan(Items(character), new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num, 1u)), null, new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(new MailAttachment(num, 1u, core, Array.Empty<byte>(), Array.Empty<byte>())));
			CashShopDelivery cashShopDelivery2 = plan2?.NewItems.SingleOrDefault();
			if ((object)cashShopDelivery2 == null)
			{
				return null;
			}
			return new GroundPickup(plan2, cashShopDelivery2.Address.Slot);
		}
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(6));
		if (num2 == 0)
		{
			return null;
		}
		Cn115StackGrantPlanner.Plan plan3 = new Cn115ShopInventory(stackables, this, options).Plan(Items(character), new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num, num2)), null, new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(new MailAttachment(num, num2, core, Array.Empty<byte>(), Array.Empty<byte>())), null, allowQuestItems: true);
		if ((object)plan3 == null)
		{
			return null;
		}
		InventoryStackUpdate? inventoryStackUpdate = plan3.Updates.FirstOrDefault();
		short? num3 = (((object)inventoryStackUpdate != null) ? new short?(inventoryStackUpdate.Before.Address.Slot) : plan3.NewItems.FirstOrDefault()?.Address.Slot);
		if (num3.HasValue)
		{
			return new GroundPickup(plan3, num3.Value);
		}
		return null;
	}

	public bool ApplyGroundPickup(CharacterRecord character, string key, uint gold, GroundPickup? pickup, AdventureCheckpoint? adventure = null)
	{
		return store.ApplyDungeonReward(character.AccountId, character.Id, key, character.Experience, 0u, character.Level, gold, null, pickup?.Plan.NewItems, pickup?.Plan.Updates, adventure);
	}

	public bool EnsureStartingEquipment(CharacterRecord character)
	{
		InventoryGrant[] array = new (short, uint)[6]
		{
			(12, 101030782u),
			(14, 400080184u),
			(15, 400180181u),
			(16, 400130181u),
			(17, 400280186u),
			(18, 400230179u)
		}.Where(((short Slot, uint Item) item) => CanWearAtStart(character, item.Item, item.Slot)).Select(((short Slot, uint Item) item) => new InventoryGrant(item.Item, new ItemAddress(3, item.Slot), NewItemState(item.Item, 999999995u))).ToArray();
		if (array.Length == 0)
		{
			return true;
		}
		return store.GrantOnce(character.AccountId, character.Id, "slayer-starting-equipment-v1", array, 0, 9, checked((short)options.EquipmentBagLastSlot));
	}

	private bool CanWearAtStart(CharacterRecord character, uint item, short slot)
	{
		PvfEquipmentRules.Rule rule = Rule(item);
		if ((object)rule != null)
		{
			string text = Cn115EquipmentSlots.Type(slot, rule.Type);
			if (text != null)
			{
				if (rule.Type != text || character.Level < rule.MinimumLevel)
				{
					return false;
				}
				if (rule.Jobs.Contains("[all]"))
				{
					return true;
				}
				string text2 = JobToken(character);
				if (text2 != null)
				{
					return rule.Jobs.Contains(text2);
				}
				return false;
			}
		}
		return false;
	}

	public string? JobToken(CharacterRecord character)
	{
		string text = Skills?.Catalog.For(character.Job).JobToken;
		if (text == null)
		{
			if (character.Job != 0)
			{
				return null;
			}
			text = "[swordman]";
		}
		return text;
	}

	public byte[] NewItemState(uint id, uint quality)
	{
		return NewItemState(id, quality, (byte[] core) => PvfEquipmentOptions.Default.FillMissing(id, core));
	}

	public byte[] NewItemState(uint id, uint quality, Func<byte[], byte[]> initializeOptions)
	{
		PvfEquipmentRules.Rule rule = Rule(id) ?? throw new InvalidDataException($"Missing equipment rules: {id}");
		byte[] array = new byte[212];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), id);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), (!rule.Type.EndsWith(" avatar]", StringComparison.Ordinal)) ? quality : 0u);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(11), checked((ushort)rule.Durability.GetValueOrDefault()));
		byte[] array2 = initializeOptions(array);
		if (array2.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(2)) != id)
		{
			throw new InvalidDataException("Equipment creation changed its instance identity");
		}
		return array2;
	}

	public byte[] NewAvatarState(uint id, byte? option = null)
	{
		if (Shape(id) != TownEquipmentCn115.Shape.Avatar)
		{
			throw new InvalidDataException("Item is not an avatar");
		}
		PvfContentRecord source = content.FindEquipment(id);
		byte? b = option;
		if (!b.HasValue)
		{
			option = Enumerable.Range(0, 256).Select((Func<int, byte?>)((int i) => (byte)i)).FirstOrDefault((byte? i) => PvfAvatarOptions.Allows(source, i.Value, avatarAbilities));
		}
		if (!option.HasValue || !PvfAvatarOptions.Allows(source, option.Value, avatarAbilities))
		{
			throw new InvalidDataException("Invalid avatar option");
		}
		byte[] array = NewItemState(id, 0u);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(11), option.Value);
		return array;
	}

	public void RequirePermanentAvatar(uint id, byte selection)
	{
		PvfContentRecord source = content.FindEquipment(id) ?? throw new InvalidDataException("Missing avatar configuration");
		if (selection == 0)
		{
			throw new InvalidDataException("Invalid avatar duration selection");
		}
		if (!ItemsNeverExpire && PvfAvatarDuration.Days(source, selection) != 0)
		{
			throw new InvalidDataException("Timed avatar delivery requires an instance expiry");
		}
	}

	public bool CanPlace(CharacterRecord character, InventoryItemRecord item, ItemAddress address)
	{
		PvfEquipmentRules.Rule rule = Rule(item.Item);
		if ((object)rule == null || item.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item || item.Sockets.Length > 65536 || item.Auxiliary.Length > 65536)
		{
			return false;
		}
		TownEquipmentCn115.Shape shape = Shape(item.Item);
		if (rule.Type == "[name tag]" && Cn115ItemExpiration.IsExpired(item.State, null, (time ?? TimeProvider.System).GetUtcNow(), ItemsNeverExpire))
		{
			return false;
		}
		if (rule.Type == "[odd]")
		{
			return CanPlaceOdd(character, item, address);
		}
		if (shape != TownEquipmentCn115.Shape.Avatar && (item.Sockets.Length != 0 || item.Auxiliary.Length != 0))
		{
			return false;
		}
		if (address.Space == 0)
		{
			if (shape != TownEquipmentCn115.Shape.Ordinary || rule.Type.StartsWith("[artifact ", StringComparison.Ordinal))
			{
				return false;
			}
			short slot = address.Slot;
			if (slot >= 3 && slot <= 8)
			{
				return true;
			}
			if (address.Slot >= 9)
			{
				return address.Slot <= options.EquipmentBagLastSlot;
			}
			return false;
		}
		if (address.Space == 1)
		{
			if (shape == TownEquipmentCn115.Shape.Avatar && address.Slot >= 0)
			{
				return address.Slot <= options.AvatarBagLastSlot;
			}
			return false;
		}
		if (address.Space == 7)
		{
			return Cn115CreatureSlots.Contains(rule.Type, address.Slot, options.CreatureBagLastSlot);
		}
		if (address.Space == 3)
		{
			string text = Cn115EquipmentSlots.Type(address.Slot, rule.Type);
			if (text != null)
			{
				string type = rule.Type;
				bool flag = ((type == "[oath]" || type == "[primer]") ? true : false);
				if (flag && (character.Level < 115 || !Cn115EquipmentSlots.PrimerFits(address.Slot, rule.Type, PvfNpcShopCatalog.Scalar(content.FindEquipment(item.Item), "[rarity]"))))
				{
					return false;
				}
				if (rule.Type == "[creature]" && Creatures != null && !Creatures.Hatched(item.Item))
				{
					return false;
				}
				byte b = Cn115EquipmentSlots.Lock(address.Slot);
				if (b != 0 && (character.EquipmentSlots & b) == 0)
				{
					return false;
				}
				if ((object)MagicSeals?.Find(item.Item) != null && MagicSealCn115.Read(item.State).Length == 0)
				{
					return false;
				}
				int num = character.Level;
				if (shape == TownEquipmentCn115.Shape.Ordinary && premiums != null && content.FindEquipment(item.Item).Sections.TryGetProperty("[rarity]", out var value) && value.GetArrayLength() == 1 && value[0].GetArrayLength() == 1 && value[0][0].TryGetInt32(out var value2))
				{
					num = checked(num + premiums.EquipmentLevelBonus(character.AccountId, value2));
				}
				string text2 = JobToken(character);
				if (text2 != null)
				{
					return PvfEquipmentRules.MeetsBaseRequirements(rule, num, text2, text);
				}
				return false;
			}
		}
		return false;
	}

	public bool Move(CharacterRecord character, ItemMoveCn115.Request move, string? operationKey = null)
	{
		if (operationKey != null && (object)store.FindUse(character.AccountId, character.Id, operationKey, ItemMoveCn115.BuildRequest(move)) != null)
		{
			return true;
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList = Items(character);
		ItemAddress left = new ItemAddress(move.Bag, move.Slot);
		ItemAddress right = new ItemAddress(move.OtherBag, move.OtherSlot);
		InventoryItemRecord inventoryItemRecord = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == left);
		InventoryItemRecord inventoryItemRecord2 = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == right);
		if (move.Count != 0)
		{
			bool num;
			if ((object)inventoryItemRecord != null)
			{
				num = !WholeSource(inventoryItemRecord);
			}
			else
			{
				if (move.Count != 1 || (object)inventoryItemRecord2 == null)
				{
					goto IL_0106;
				}
				num = (object)Rule(inventoryItemRecord2.Item) == null;
			}
			if (num)
			{
				goto IL_0106;
			}
		}
		if (move.Bag == 1 && move.OtherBag == 3 && (object)inventoryItemRecord != null && (object)inventoryItemRecord2 != null && IsClone(inventoryItemRecord2.Item))
		{
			if (move.AppearanceFlag == 1 && move.Item == 0 && move.OtherItem == inventoryItemRecord.Item)
			{
				return store.SetAppearance(character.AccountId, character.Id, inventoryItemRecord2.Instance, inventoryItemRecord.Instance, clear: true, (InventoryItemRecord original, InventoryItemRecord look) => original.Address == right && look.Address == left && look.Item == move.OtherItem);
			}
			if (move.AppearanceFlag == 0 && move.Item == inventoryItemRecord.Item && move.OtherItem == inventoryItemRecord2.Item && !IsClone(inventoryItemRecord.Item))
			{
				return store.SetAppearance(character.AccountId, character.Id, inventoryItemRecord2.Instance, inventoryItemRecord.Instance, clear: false, (InventoryItemRecord original, InventoryItemRecord look) => original.Address == right && look.Address == left && original.Item == move.OtherItem && look.Item == move.Item && CanPlace(character, look, right) && Rule(original.Item)?.Type == Rule(look.Item)?.Type);
			}
		}
		if (move.AppearanceFlag != 0)
		{
			return false;
		}
		return Creatures?.TryHatchOnEquip(character, move, readOnlyList, operationKey) ?? store.Swap(character.AccountId, character.Id, new ItemAddress(move.Bag, move.Slot), move.Item, new ItemAddress(move.OtherBag, move.OtherSlot), move.OtherItem, (InventoryItemRecord item, ItemAddress address) => (move.Count == 0 || item.Address != left || WholeSource(item)) && CanPlaceMovedItem(character, item, address), operationKey, (operationKey == null) ? null : ItemMoveCn115.BuildRequest(move), (operationKey == null) ? null : ItemMoveCn115.BuildSuccess(move, Convert.FromHexString(options.EquipmentMoveTrailerHex)), InheritAvatarAppearance, UnsealWornOdd);
		IL_0106:
		return false;
		bool WholeSource(InventoryItemRecord item)
		{
			if ((object)Rule(item.Item) == null)
			{
				if (item.State.Length == 212)
				{
					return move.Count == BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
				}
				return false;
			}
			return move.Count == 1;
		}
	}

	private bool CanPlaceMovedItem(CharacterRecord character, InventoryItemRecord item, ItemAddress address)
	{
		if ((object)Rule(item.Item) != null)
		{
			return CanPlace(character, item, address);
		}
		if (item.State.Length == 212 && item.Sockets.Length == 0 && item.Auxiliary.Length == 0)
		{
			byte[] fusion = item.Fusion;
			if ((fusion == null || fusion.Length <= 0) && BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == item.Item)
			{
				PvfContentRecord pvfContentRecord = Stackable(item.Item);
				if ((object)pvfContentRecord != null)
				{
					PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
					if (Cn115StackableSlots.Space(rule) == address.Space)
					{
						return Cn115StackableSlots.CanPlace(rule, address.Slot, options);
					}
					return false;
				}
			}
		}
		return false;
	}

	private long? InheritAvatarAppearance(InventoryItemRecord item, InventoryItemRecord? previous, InventoryItemRecord? previousLook, ItemAddress destination)
	{
		if (destination.Space != 3 || (object)previous == null || previous.Address != destination || !IsClone(item.Item) || Shape(item.Item) != TownEquipmentCn115.Shape.Avatar)
		{
			return null;
		}
		InventoryItemRecord inventoryItemRecord = (IsClone(previous.Item) ? previousLook : previous);
		if ((object)inventoryItemRecord == null || IsClone(inventoryItemRecord.Item) || !(Rule(item.Item)?.Type == Rule(inventoryItemRecord.Item)?.Type))
		{
			return null;
		}
		return inventoryItemRecord.Instance;
	}

	public byte[][] Worn(CharacterRecord character)
	{
		byte[] suffix = Convert.FromHexString(options.EquipmentStateSuffixHex);
		if (suffix.Length != 151)
		{
			throw new InvalidDataException("Invalid configured equipment suffix");
		}
		IReadOnlyList<InventoryItemRecord> items = Items(character);
		IReadOnlyDictionary<long, long> links = store.AppearanceLinks(character.AccountId, character.Id);
		if (Creatures != null)
		{
			items = Creatures.Project(character, items);
		}
		return items.Where((InventoryItemRecord i) => i.Address.Space == 3).Select((InventoryItemRecord item) =>
		{
			if (item.State.Length != 212 || item.Address.Slot > 255)
			{
				throw new InvalidDataException("Invalid stored equipment");
			}
			byte[] array = new byte[40];
			array[0] = checked((byte)item.Address.Slot);
			EquipmentInstanceCn115.ProjectPrefix(item.State, array);
			if (links.TryGetValue(item.Instance, out var linked))
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(24), items.Single((InventoryItemRecord i) => i.Instance == linked).Item);
			}
			TownEquipmentCn115.Shape shape = Shape(item.Item);
			return TownEquipmentCn115.Build(new TownEquipmentCn115.Item[1]
			{
				new TownEquipmentCn115.Item(array, (shape == TownEquipmentCn115.Shape.Avatar) ? item.Sockets : null, (shape == TownEquipmentCn115.Shape.Avatar) ? item.Auxiliary : null, (shape == TownEquipmentCn115.Shape.Creature) ? new byte[5] : null, EquipmentInstanceCn115.ProjectChronicles(item.State), item.State.AsSpan(56, 4).ToArray(), Array.Empty<byte[]>(), EquipmentInstanceCn115.ProjectState(item.State, suffix), MagicSealCn115.Read(item.State), (MagicSealCn115.Read(item.State).Length == 0) ? null : item.State.AsSpan(81, (item.State[82] == byte.MaxValue) ? 2 : 6).ToArray())
			});
		}).ToArray();
	}

	public TownSlayerEntityCn115.Equipment[] Appearance(CharacterRecord character)
	{
		IReadOnlyList<InventoryItemRecord> items = Items(character);
		IReadOnlyDictionary<long, long> links = store.AppearanceLinks(character.AccountId, character.Id);
		bool shield = character.Job == 12;
		return items.Where((InventoryItemRecord i) =>
		{
			bool flag = i.Address.Space == 3;
			if (flag)
			{
				bool flag2 = i.Address.Slot <= 13;
				if (!flag2)
				{
					short slot = i.Address.Slot;
					bool flag3 = (uint)(slot - 27) <= 4u;
					flag2 = flag3;
				}
				flag = flag2 || (shield && i.Address.Slot == 24);
			}
			return flag;
		}).Select((InventoryItemRecord item) =>
		{
			byte[] array = new byte[26];
			if (links.TryGetValue(item.Instance, out var look))
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), items.Single((InventoryItemRecord i) => i.Instance == look).Item);
			}
			if (Shape(item.Item) != TownEquipmentCn115.Shape.Avatar)
			{
				array[0] = (byte)(EquipmentEnhancementCn115.Read(item.State).Reinforcement << 1);
			}
			return new TownSlayerEntityCn115.Equipment(checked((byte)item.Address.Slot), item.Item, new byte[4], array);
		}).ToArray();
	}

	public CharacterRosterCn115.Equipment[] RosterAppearance(CharacterRecord character)
	{
		return (from appearance in Appearance(character)
			select new CharacterRosterCn115.Equipment(appearance.Slot, appearance.ItemId, appearance.Data, appearance.Tail)).ToArray();
	}

	public byte[] EntityTail(CharacterRecord character)
	{
		byte[] tail = StarEmblemCn115.Apply(Convert.FromHexString(options.TownEntityTailHex), (from s in store.StarEmblems(character.AccountId, character.Id)
			select new StarEmblemCn115.Entry(s.Group, s.Slot, s.Item)).ToArray());
		tail = OdysseyIdentityCn115.Entity(tail, character.IsOdyssey);
		if (BlackDiamond != null)
		{
			tail = BlackDiamondCn115.Entity(tail, BlackDiamond.Active(character.AccountId));
		}
		tail = NameTagEntity(character, tail);
		tail = Creatures?.WorldAppearance(character, tail) ?? tail;
		return Disguises?.Project(character, tail) ?? tail;
	}

	public byte[] EntityState(CharacterRecord character)
	{
		byte[] array = FameStateCn115.Entity(Convert.FromHexString(options.TownEntityStateHex), Fame(character));
		array = RosterUnlocks?.ProjectEntity(character.AccountId, character.Id, array) ?? array;
		return ArtifactAvatars?.Project(character, array) ?? array;
	}

	public byte[] BuildAppearance(GameConnectionState connection, CharacterRecord character)
	{
		byte[] array = TownSlayerEntityCn115.Build(new TownSlayerEntityCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, EntityState(character), checked((ushort)character.Id), character.NameBytes, new byte[5]
		{
			character.Job,
			AwakeningCn115.PackGrowth(character.Growth, character.Awakening),
			character.Level,
			0,
			0
		}, Appearance(character), EntityTail(character)));
		return Cn115PacketCipher.BuildOp2(connection.Cn115KeyMaterial, array, compressed: true);
	}

	public byte[][] BuildRefresh(GameConnectionState connection, CharacterRecord character)
	{
		byte[][] array = new byte[2][]
		{
			BuildAppearance(connection, character),
			BuildStats(connection, character)
		};
		if (connection.QuestAdventure == null && !connection.QuestDungeonMenu && (!connection.SceneEntrySent || connection.TutorialReturnSent))
		{
			return array;
		}
		byte[] array2 = UserStateCn115.Scene(checked((ushort)character.Id));
		byte[][] array3 = array;
		int num = 0;
		byte[][] array4 = new byte[1 + array3.Length][];
		ReadOnlySpan<byte[]> readOnlySpan = new ReadOnlySpan<byte[]>(array3);
		readOnlySpan.CopyTo(new Span<byte[]>(array4).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		array4[num] = GamePacketCn115.Seal(0, 3, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 3, array2, encrypt: true));
		return array4;
	}

	public byte[] BuildStats(GameConnectionState connection, CharacterRecord character)
	{
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		byte[] array = Convert.FromHexString(options.TownStatsFooterHex);
		uint? explorerLevelSent = ExplorerLevel?.Invoke(character);
		if (explorerLevelSent.HasValue)
		{
			uint valueOrDefault = explorerLevelSent.GetValueOrDefault();
			array = ExplorerEffectCn115.Footer(array, valueOrDefault);
		}
		uint fame = Fame(character);
		byte[] skills = Convert.FromHexString(options.TownSkillsHex);
		if (skills.Length % 3 != 0)
		{
			throw new InvalidDataException("Invalid configured skill rows");
		}
		byte[][] skills2 = (from i in Enumerable.Range(0, skills.Length / 3)
			select skills.AsSpan(i * 3, 3).ToArray()).ToArray();
		byte[] array2 = TownSlayerStatsCn115.Build(checked(new TownSlayerStatsCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, EquipmentSlotLocksCn115.Stats(FameStateCn115.Stats(Convert.FromHexString(options.TownStatsStateHex), fame), character.EquipmentSlots), (ushort)character.Id, (ulong)character.Experience, PvfCharacterStats.Default.Build(character, Convert.FromHexString(options.TownCombatHex)), EquipmentSlotLocksCn115.ExtraEquipment(character.EquipmentSlots), Worn(character), NameTagStats(character), new byte[8], byte.MaxValue, Skills?.Stats(character) ?? new TownSlayerStatsCn115.SkillPage[2]
		{
			new TownSlayerStatsCn115.SkillPage(skills2, new byte[53]),
			new TownSlayerStatsCn115.SkillPage(skills2, new byte[53])
		}, Creatures?.WornLevel(character) ?? 0, Array.Empty<byte[]>(), array)), Shape);
		connection.ExplorerLevelSent = explorerLevelSent;
		return Cn115PacketCipher.BuildOp2(cn115KeyMaterial, array2, compressed: true);
	}

	public async Task RefreshAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		byte[][] frames = BuildRefresh(connection, character);
		await connection.Sink.SendAsync(frames[0], "CN115 saved equipment appearance", ct);
		await connection.Sink.SendAsync(frames[1], "CN115 saved equipment stats", ct);
		if (frames.Length == 3)
		{
			await connection.Sink.SendAsync(frames[2], "CN115 restore scene state after equipment refresh", ct);
		}
		if (Creatures != null)
		{
			await Creatures.SendGrowthAsync(connection, character, ct);
		}
		if (OathSelection != null)
		{
			await OathSelection.SendAsync(connection, character, ct);
		}
		if (BuffSwap != null)
		{
			await BuffSwap.SendAsync(connection, character, force: false, ct);
		}
	}

	public byte[][] BuildBags(GameConnectionState connection, CharacterRecord character, IReadOnlyList<InventoryItemRecord>? owned = null, uint? gold = null)
	{
		IReadOnlyDictionary<uint, uint> shared = store.SharedMaterials(character.AccountId);
		IReadOnlyList<InventoryItemRecord> readOnlyList = owned ?? Items(character);
		if (Creatures != null)
		{
			readOnlyList = Creatures.Project(character, readOnlyList);
		}
		if (AccountCommonItemsEnabled)
		{
			IReadOnlyList<InventoryItemRecord> readOnlyList2 = readOnlyList;
			IReadOnlyList<InventoryItemRecord> readOnlyList3 = store.AccountCommonItems(character.AccountId);
			int num = 0;
			InventoryItemRecord[] array = new InventoryItemRecord[readOnlyList2.Count + readOnlyList3.Count];
			foreach (InventoryItemRecord item2 in readOnlyList2)
			{
				array[num] = item2;
				num++;
			}
			foreach (InventoryItemRecord item3 in readOnlyList3)
			{
				array[num] = item3;
				num++;
			}
			readOnlyList = new _003C_003Ez__ReadOnlyArray<InventoryItemRecord>(array);
		}
		List<byte[]> list = new List<byte[]>();
		byte[] array2 = ((!AccountCommonItemsEnabled) ? new byte[6] { 0, 1, 7, 36, 47, 48 } : new byte[8] { 0, 1, 7, 36, 44, 45, 47, 48 });
		foreach (byte space in array2)
		{
			InventoryListCn115.Item[] array3 = readOnlyList.Where((InventoryItemRecord i) => i.Address.Space == space).Select((InventoryItemRecord i) =>
			{
				byte[] array10 = i.State.ToArray();
				if (array10.Length != 212)
				{
					throw new InvalidDataException("Invalid stored inventory state");
				}
				BinaryPrimitives.WriteInt16LittleEndian(array10, i.Address.Slot);
				return new InventoryListCn115.Item(array10, (space == 1) ? i.Sockets : Array.Empty<byte>(), (space == 1) ? i.Auxiliary : Array.Empty<byte>())
				{
					AvatarSuffix = ((space == 1) ? i.AvatarSuffix : 0u)
				};
			}).ToArray();
			if (space == 0)
			{
				byte[] array4 = new byte[212];
				BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(6), gold ?? checked((uint)store.Gold(character.AccountId, character.Id)));
				InventoryListCn115.Item item = new InventoryListCn115.Item(array4, Array.Empty<byte>(), Array.Empty<byte>());
				InventoryListCn115.Item[] array5 = array3;
				int num2 = 0;
				InventoryListCn115.Item[] array6 = new InventoryListCn115.Item[1 + array5.Length];
				array6[num2] = item;
				num2++;
				ReadOnlySpan<InventoryListCn115.Item> readOnlySpan = new ReadOnlySpan<InventoryListCn115.Item>(array5);
				readOnlySpan.CopyTo(new Span<InventoryListCn115.Item>(array6).Slice(num2, readOnlySpan.Length));
				num2 += readOnlySpan.Length;
				array3 = array6;
			}
			if (space == 36)
			{
				array3 = SqliteAccountMaterialStore.ItemIds.Select((uint num3, int index) =>
				{
					byte[] array10 = new byte[212];
					BinaryPrimitives.WriteInt16LittleEndian(array10, checked((short)(363 + index)));
					BinaryPrimitives.WriteUInt32LittleEndian(array10.AsSpan(2), num3);
					BinaryPrimitives.WriteUInt32LittleEndian(array10.AsSpan(6), shared.GetValueOrDefault(num3));
					return new InventoryListCn115.Item(array10, Array.Empty<byte>(), Array.Empty<byte>());
				}).ToArray();
			}
			byte[] array7 = InventoryListCn115.Build(new InventoryListCn115.Body(space, (ushort)((space == 0) ? Expansion(character) : 0), array3));
			using MemoryStream memoryStream = new MemoryStream();
			using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
			{
				zLibStream.Write(array7);
			}
			byte[] array8 = memoryStream.ToArray();
			byte[] array9 = new byte[(array8.Length + 7) / 8 * 8];
			array8.CopyTo(array9, 0);
			list.Add(GamePacketCn115.Seal(0, 13, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 13, array9, encrypt: true), compressed: true));
		}
		return list.ToArray();
	}

	public async Task SendBagsAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		EnsureFixedExpirations(character);
		EnsureAccountCommonItems(character);
		EnsureWeiyangSlots(character);
		EnsureEmblemSlots(character);
		EnsurePetFoodSlots(character);
		EnsureRecipeSlots(character);
		EnsureCharmSlots(character);
		EnsureCreatureSlots(character);
		EnsureEquipmentOptions(character);
		if (Creatures != null)
		{
			await Creatures.SendListAsync(connection, character, ct);
		}
		InventoryCraftState craftView = store.ReadCraftState(character.AccountId, character.Id);
		byte[][] array = BuildBags(connection, character, craftView.Items, craftView.Gold);
		foreach (byte[] array2 in array)
		{
			await connection.Sink.SendAsync(array2, "CN115 owned inventory snapshot", ct);
		}
		Cn115WeiyangCraftViews.Remember(connection, craftView);
		if (EmblemUpgrade != null)
		{
			await EmblemUpgrade.SendAsync(connection, character, ct);
		}
	}

	public bool EnsureCreatureSlots(CharacterRecord character)
	{
		IReadOnlyList<InventoryItemRecord> source = Items(character);
		HashSet<int> hashSet = source.Where((InventoryItemRecord i) => i.Address.Space == 7).Select((Func<InventoryItemRecord, int>)((InventoryItemRecord i) => i.Address.Slot)).ToHashSet();
		List<(InventoryItemRecord, ItemAddress)> list = new List<(InventoryItemRecord, ItemAddress)>();
		foreach (InventoryItemRecord item in source.Where((InventoryItemRecord i) => i.Address.Space == 7))
		{
			PvfEquipmentRules.Rule rule = Rule(item.Item);
			if ((object)rule == null)
			{
				continue;
			}
			(int, int)? tuple = Cn115CreatureSlots.Range(rule.Type, options.CreatureBagLastSlot);
			if (!tuple.HasValue)
			{
				continue;
			}
			(int, int) valueOrDefault = tuple.GetValueOrDefault();
			if (!Cn115CreatureSlots.Contains(rule.Type, item.Address.Slot, options.CreatureBagLastSlot))
			{
				var (num, _) = valueOrDefault;
				for (; num <= valueOrDefault.Item2 && hashSet.Contains(num); num++)
				{
				}
				if (num > valueOrDefault.Item2)
				{
					return false;
				}
				hashSet.Add(num);
				list.Add((item, new ItemAddress(7, checked((short)num))));
			}
		}
		if (list.Count != 0)
		{
			return store.Relocate(character.AccountId, character.Id, list);
		}
		return true;
	}

	public bool EnsurePetFoodSlots(CharacterRecord character)
	{
		if (stackables == null)
		{
			return true;
		}
		IReadOnlyList<InventoryItemRecord> source = Items(character);
		List<InventoryItemRecord> list = new List<InventoryItemRecord>();
		foreach (InventoryItemRecord item in source.Where((InventoryItemRecord i) => i.Address.Space == 0 && i.Address.Slot >= 3))
		{
			if (item.State.Length != 212)
			{
				continue;
			}
			PvfContentRecord pvfContentRecord = stackables.FindStackable(item.Item);
			if ((object)pvfContentRecord == null)
			{
				continue;
			}
			try
			{
				if (PvfStackableInventoryRules.Read(pvfContentRecord).Type == "[feed]")
				{
					list.Add(item);
				}
			}
			catch (InvalidDataException)
			{
			}
		}
		HashSet<short> occupied = (from i in source
			where i.Address.Space == 7
			select i.Address.Slot).ToHashSet();
		int[] empty = (from s in Enumerable.Range(376, 56)
			where !occupied.Contains((short)s)
			select s).Take(list.Count).ToArray();
		if (empty.Length != list.Count)
		{
			return false;
		}
		if (list.Count != 0)
		{
			return store.Relocate(character.AccountId, character.Id, list.Select((InventoryItemRecord item, int i) => (item: item, new ItemAddress(7, (short)empty[i]))).ToArray());
		}
		return true;
	}

	public CashEquipmentActivation PlanNameTag(CharacterRecord character, Cn115CashShopCatalog.Product product, uint quantity)
	{
		if (product.Section != "visual" || product.Raw.Length != 8 || quantity == 0 || product.Raw[3].GetInt32() <= 0 || Rule(product.Item)?.Type != "[name tag]" || !CanWearAtStart(character, product.Item, 30))
		{
			throw new InvalidDataException("Unsupported visual service or name tag requirements");
		}
		ItemAddress address = new ItemAddress(3, 30);
		InventoryItemRecord inventoryItemRecord = store.List(character.AccountId, character.Id).SingleOrDefault((InventoryItemRecord i) => i.Address == address);
		if ((object)inventoryItemRecord != null)
		{
			if (!(Rule(inventoryItemRecord.Item)?.Type != "[name tag]") && inventoryItemRecord.Sockets.Length == 0 && inventoryItemRecord.Auxiliary.Length == 0)
			{
				byte[] fusion = inventoryItemRecord.Fusion;
				if (fusion == null || fusion.Length <= 0)
				{
					goto IL_0108;
				}
			}
			throw new InvalidDataException("Unexpected name tag slot contents");
		}
		goto IL_0108;
		IL_0108:
		byte[] array = ((inventoryItemRecord?.Item == product.Item) ? inventoryItemRecord.State.ToArray() : NewItemState(product.Item, options.ShopEquipmentQuality));
		BinaryPrimitives.WriteInt16LittleEndian(array, address.Slot);
		long val = (time ?? TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
		uint num = ((inventoryItemRecord?.Item == product.Item) ? BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(56)) : 0u);
		checked
		{
			long num2 = (ItemsNeverExpire ? 0 : (Math.Max(val, num) + product.Raw[3].GetInt64() * 86400 * quantity));
			if (num2 >= int.MaxValue)
			{
				throw new InvalidDataException("Name tag duration exceeds client timestamp range");
			}
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(56), (uint)num2);
			return new CashEquipmentActivation(inventoryItemRecord, new CashShopDelivery(product.Item, address, array, Array.Empty<byte>(), Array.Empty<byte>()));
		}
	}

	private bool IsExpiredNameTag(InventoryItemRecord item)
	{
		if (item.Address == new ItemAddress(3, 30) && Rule(item.Item)?.Type == "[name tag]")
		{
			return Cn115ItemExpiration.IsExpired(item.State, null, (time ?? TimeProvider.System).GetUtcNow(), ItemsNeverExpire);
		}
		return false;
	}

	private (uint Item, uint Expiry) NameTag(CharacterRecord character)
	{
		InventoryItemRecord inventoryItemRecord = Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 30));
		return (Item: inventoryItemRecord?.Item ?? 0, Expiry: ((object)inventoryItemRecord != null && !ItemsNeverExpire) ? BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(56)) : 0u);
	}

	public byte[] NameTagStats(CharacterRecord character)
	{
		(uint, uint) tuple = NameTag(character);
		return NameTagCn115.Stats(tuple.Item1, tuple.Item2);
	}

	private byte[] NameTagEntity(CharacterRecord character, byte[] tail)
	{
		(uint, uint) tuple = NameTag(character);
		return NameTagCn115.Entity(tail, tuple.Item1, tuple.Item2);
	}

	public bool EnsureRecipeSlots(CharacterRecord character)
	{
		if (stackables == null)
		{
			return true;
		}
		IReadOnlyList<InventoryItemRecord> source = Items(character);
		InventoryItemRecord[] array = source.Where((InventoryItemRecord i) => i.Address.Space == 0 && i.Address.Slot >= options.ShopMaterialFirstSlot && i.Address.Slot <= options.ShopMaterialLastSlot && i.State.Length == 212 && IsRecipe(i)).ToArray();
		HashSet<short> occupied = (from i in source
			where i.Address.Space == 0
			select i.Address.Slot).ToHashSet();
		int[] empty = (from s in Enumerable.Range(options.ShopConsumableFirstSlot, options.ShopConsumableLastSlot - options.ShopConsumableFirstSlot + 1)
			where !occupied.Contains((short)s)
			select s).Take(array.Length).ToArray();
		if (empty.Length == array.Length)
		{
			if (array.Length != 0)
			{
				return store.Relocate(character.AccountId, character.Id, array.Select((InventoryItemRecord item, int i) => (item: item, new ItemAddress(0, (short)empty[i]))).ToArray());
			}
			return true;
		}
		return false;
		bool IsRecipe(InventoryItemRecord item)
		{
			try
			{
				PvfContentRecord pvfContentRecord = stackables.FindStackable(item.Item);
				return (object)pvfContentRecord != null && PvfStackableInventoryRules.Read(pvfContentRecord).Type == "[recipe]";
			}
			catch (InvalidDataException)
			{
				return false;
			}
		}
	}

	private byte[]? UnsealWornOdd(InventoryItemRecord item, ItemAddress destination)
	{
		bool flag = destination.Space != 47;
		if (!flag)
		{
			short slot = destination.Slot;
			bool flag2 = ((slot < 200 || slot > 208) ? true : false);
			flag = flag2;
		}
		if (!flag && item.State.Length == 212 && item.State[13] == 1)
		{
			PvfContentRecord pvfContentRecord = Equipment(item.Item);
			if ((object)pvfContentRecord != null && PvfUpgradeTicket.Values(pvfContentRecord, "[attach type]").Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() == "[sealing]"))
			{
				byte[] array = item.State.ToArray();
				array[13] = 0;
				return array;
			}
		}
		return null;
	}

	public PvfWeiyangOddCatalog.Mount[] OddMounts(uint item)
	{
		if (!(Rule(item)?.Type != "[odd]"))
		{
			PvfContentRecord pvfContentRecord = content.FindEquipment(item);
			if ((object)pvfContentRecord != null && pvfContentRecord.Sections.TryGetProperty("[mounting slot]", out var value) && value.GetArrayLength() == 1)
			{
				PvfWeiyangOddCatalog.Mount?[] array = (from v in value[0].EnumerateArray()
					select (v.ValueKind != JsonValueKind.String) ? ((PvfWeiyangOddCatalog.Mount?)null) : PvfWeiyangOddCatalog.Mounting(v.GetString())).ToArray();
				if (array.Length == 0 || array.Any((PvfWeiyangOddCatalog.Mount? v) => !v.HasValue) || array.Distinct().Count() != array.Length || (array.Length > 1 && array.Contains(PvfWeiyangOddCatalog.Mount.Real, null)))
				{
					return Array.Empty<PvfWeiyangOddCatalog.Mount>();
				}
				return array.Select((PvfWeiyangOddCatalog.Mount? v) => v.Value).ToArray();
			}
		}
		return Array.Empty<PvfWeiyangOddCatalog.Mount>();
	}

	public int OddPower(CharacterRecord character)
	{
		PvfWeiyangOddCatalog pvfWeiyangOddCatalog = WeiyangOdds ?? throw new InvalidOperationException("Current-client odd power rules are not loaded");
		int num = 0;
		foreach (InventoryItemRecord item in Items(character).Where((InventoryItemRecord i) =>
		{
			if (i.Address.Space == 47)
			{
				short slot = i.Address.Slot;
				if (slot >= 201)
				{
					return slot <= 208;
				}
				return false;
			}
			return false;
		}))
		{
			PvfWeiyangOddCatalog.Mount[] array = OddMounts(item.Item);
			if (array != null && array.Length > 0 && !array.Contains(PvfWeiyangOddCatalog.Mount.Real, null) && array.Any((PvfWeiyangOddCatalog.Mount m) =>
			{
				(short, short) tuple = PvfWeiyangOddCatalog.WornRange(m);
				return item.Address.Slot >= tuple.Item1 && item.Address.Slot <= tuple.Item2;
			}))
			{
				num = checked(num + pvfWeiyangOddCatalog.Power(item.State));
			}
		}
		return num;
	}

	private bool CanPlaceOdd(CharacterRecord character, InventoryItemRecord item, ItemAddress address)
	{
		PvfWeiyangOddCatalog.Mount[] array = OddMounts(item.Item);
		if (address.Space != 47 || array.Length == 0)
		{
			return false;
		}
		(int, int) tuple = (array.Contains(PvfWeiyangOddCatalog.Mount.Real, null) ? (0, 99) : (100, 199));
		if (address.Slot >= tuple.Item1 && address.Slot <= tuple.Item2)
		{
			return true;
		}
		if (array.Any((PvfWeiyangOddCatalog.Mount m) =>
		{
			(short, short) tuple2 = PvfWeiyangOddCatalog.WornRange(m);
			return address.Slot >= tuple2.Item1 && address.Slot <= tuple2.Item2;
		}))
		{
			PvfEquipmentRules.Rule rule = Rule(item.Item);
			if ((object)rule != null)
			{
				string text = JobToken(character);
				if (text != null)
				{
					return PvfEquipmentRules.MeetsBaseRequirements(rule, character.Level, text, "[odd]");
				}
			}
		}
		return false;
	}

	public (short First, short Last)? OddBagRange(uint item)
	{
		PvfWeiyangOddCatalog.Mount[] array = OddMounts(item);
		if (array.Length == 0)
		{
			return null;
		}
		return ((short, short))(array.Contains(PvfWeiyangOddCatalog.Mount.Real, null) ? (0, 99) : (100, 199));
	}

	public bool EnsureWeiyangSlots(CharacterRecord character)
	{
		IReadOnlyList<InventoryItemRecord> source = Items(character);
		HashSet<ItemAddress> hashSet = source.Select((InventoryItemRecord i) => i.Address).ToHashSet();
		List<(InventoryItemRecord, ItemAddress)> list = new List<(InventoryItemRecord, ItemAddress)>();
		foreach (InventoryItemRecord item in from i in source
			where i.Address.Space == 0 && i.Address.Slot >= 3
			orderby i.Instance
			select i)
		{
			(short, short)? tuple = OddBagRange(item.Item);
			byte space;
			short num;
			short num2;
			if (tuple.HasValue)
			{
				(short, short) valueOrDefault = tuple.GetValueOrDefault();
				space = 47;
				(num, num2) = valueOrDefault;
			}
			else
			{
				if (!Compass(item.Item))
				{
					continue;
				}
				space = 48;
				num = 0;
				num2 = 99;
			}
			if (item.State.Length != 212)
			{
				return false;
			}
			int num3;
			for (num3 = num; num3 <= num2 && hashSet.Contains(new ItemAddress(space, (short)num3)); num3++)
			{
			}
			if (num3 > num2)
			{
				return false;
			}
			ItemAddress itemAddress = new ItemAddress(space, (short)num3);
			hashSet.Add(itemAddress);
			list.Add((item, itemAddress));
		}
		if (list.Count != 0)
		{
			return store.Relocate(character.AccountId, character.Id, list);
		}
		return true;
		bool Compass(uint item)
		{
			PvfContentRecord pvfContentRecord = stackables?.FindStackable(item);
			if ((object)pvfContentRecord == null)
			{
				return false;
			}
			try
			{
				return PvfStackableInventoryRules.Read(pvfContentRecord).Type == "[compass]";
			}
			catch (InvalidDataException)
			{
				return false;
			}
		}
	}
}
