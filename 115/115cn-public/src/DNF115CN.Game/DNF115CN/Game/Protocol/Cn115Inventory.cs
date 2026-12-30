using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Inventory(SqliteInventoryStore store, PvfContentStore content, Cn115BootstrapOptions options, PvfAvatarAbilityCatalog? avatarAbilities = null, Cn115Premiums? premiums = null, PvfContentStore? stackables = null, PvfFameCatalog? fameCatalog = null, TimeProvider? time = null, PvfEquipmentArmory? armoryCatalog = null, PvfEquipmentOptions? equipmentOptions = null)
{

	public sealed record GroundPickup(Cn115StackGrantPlanner.Plan Plan, short Slot);

	private readonly ConcurrentDictionary<uint, PvfEquipmentRules.Rule> _rules = new ConcurrentDictionary<uint, PvfEquipmentRules.Rule>();

	private readonly ConcurrentDictionary<uint, byte> _ruleMisses = new ConcurrentDictionary<uint, byte>();

	private readonly ConcurrentDictionary<uint, bool> _clones = new ConcurrentDictionary<uint, bool>();

	private readonly ConcurrentDictionary<uint, uint> _fame = new ConcurrentDictionary<uint, uint>();

	internal SqliteInventoryStore Store => store;

	public IReadOnlySet<uint>? TitleUseItems { get; set; }

	public Cn115Skills? Skills { get; set; }

	public Cn110TutorialRewards? TutorialRewards { get; set; }

	public Cn110ExpertJobs? ExpertJobs { get; set; }

	public Cn115ArtifactAvatars? ArtifactAvatars { get; set; }

	public Cn115Disguises? Disguises { get; set; }

	public Cn110AccountItems? AccountItems { get; set; }

	public Cn115RosterUnlocks? RosterUnlocks { get; set; }

	public Cn115Achievements? Achievements { get; set; }

	public Func<CharacterRecord, (byte State, byte Ring, uint Decoration)>? MarriageState { get; set; }

	public Cn115BlackDiamond? BlackDiamond { get; set; }

	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; set; }

	public Func<CharacterRecord, byte[]?>? ExplorerName { get; set; }

	public Func<CharacterRecord, uint>? ExplorerLevel { get; set; }

	public Func<CharacterRecord, long?>? AccountExperience { get; set; }

	public PvfMagicSealCatalog? MagicSeals { get; set; }

	public Cn115EquipmentArmory Armory { get; } = new Cn115EquipmentArmory(store, options, armoryCatalog, content);

	public Cn115OptionCollection? OptionCollection { get; set; }

	public PvfOptionSystemsCatalog? OptionSystems { get; set; }

	public PvfSoleEquipmentCatalog? SoleEquipment { get; set; }

	public Cn115SoleEquipment? SoleEquipmentService { get; set; }

	public PvfEquipmentPointCatalog? EquipmentPoints { get; set; }

	public Cn115FameMaximumStore? FameMaximum { get; set; }

	public Func<CharacterRecord, Cn110GuildCombatBonus>? GuildCombatBonus { get; set; }

	public Func<CharacterRecord, Cn110GuildCombatBonus>? DungeonCombatBonus { get; set; }

	public Func<CharacterRecord, GuildIdentityCn115.Entry?>? GuildEntityIdentity { get; set; }

	public bool CanBuildAppearance
	{
		get
		{
			if (options.TownEntityStateHex.Length == 328)
			{
				return options.TownEntityTailHex.Length >= 522;
			}
			return false;
		}
	}

	public Func<long, byte, byte, int>? GuildUpgradeBonusPercent { get; set; }

	public Func<long, byte, int>? GuildForgingBonusPercent { get; set; }

	public PvfSymbolFameCatalog? SymbolFame { get; set; }

	public PvfSeasonFameCatalog? SeasonFame { get; set; }

	public Cn115KnightShields? KnightShields { get; set; }

	public Cn115NpcFavor? NpcFavor { get; set; }

	public Cn115CubeContract? CubeContract { get; set; }

	public Cn115Creatures? Creatures { get; set; }

	public Cn115OathSelection? OathSelection { get; set; }

	public Cn115Season? SeasonLevel { get; set; }

	public Cn115SkyExploration? SkyExploration { get; set; }

	public Cn115BuffSwap? BuffSwap { get; set; }

	public Cn115EmblemUpgrade? EmblemUpgrade { get; set; }

	public Cn115SymbolEmblemResonance? SymbolEmblemResonance { get; set; }

	public bool AccountCommonItemsEnabled { get; set; }

	public bool ItemsNeverExpire => options.LocalPermanentItems;

	public PvfDevilContractCatalog? DevilContracts { get; set; }

	public PvfWeiyangOddCatalog? WeiyangOdds { get; set; }

	public PvfWeiyangFameCatalog? WeiyangFame { get; set; }

	public PvfCharacterStats? CharacterStats { get; set; }

	public bool CanBuildStats
	{
		get
		{
			if ((CharacterStats != null || PvfGameContent.Current != null) && options.TownCombatHex.Length == 174 && options.TownStatsStateHex.Length == 504)
			{
				return options.TownStatsFooterHex.Length == 38;
			}
			return false;
		}
	}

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

	internal bool IsOrdinaryEquipmentMove(ItemMoveCn115.Request move)
	{
		bool flag = move.Bag == 0 && move.OtherBag == 3;
		if ((!flag && (move.Bag != 3 || move.OtherBag != 0)) || move.AppearanceFlag != 0 || move.Count > 1)
		{
			return false;
		}
		short num = (flag ? move.Slot : move.OtherSlot);
		short num2 = (flag ? move.OtherSlot : move.Slot);
		bool flag2 = num >= 9 && num <= options.EquipmentBagLastSlot;
		if (flag2)
		{
			bool flag3;
			switch (num2)
			{
			case 12:
			case 13:
			case 14:
			case 15:
			case 16:
			case 17:
			case 18:
			case 19:
			case 20:
			case 21:
			case 22:
			case 23:
			case 24:
			case 25:
				flag3 = true;
				break;
			default:
				flag3 = false;
				break;
			}
			flag2 = flag3;
		}
		return flag2;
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
		return (from i in store.ListWithAccountCommonItems(character.AccountId, character.Id)
			where i.Address.Space != 254
			select i).ToArray();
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
					if (fusion == null || fusion.Length == 0)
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
			group i by (byte)((!PvfStackableInventoryRules.Read(stackables.FindStackable(i.Item)).AccountInventory) ? 45u : 44u))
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

	internal IReadOnlyDictionary<long, long> AppearanceLinks(CharacterRecord character)
	{
		return store.AppearanceLinks(character.AccountId, character.Id);
	}

	public PvfContentRecord? Stackable(uint item)
	{
		return stackables?.FindStackable(item);
	}

	public uint Fame(CharacterRecord character)
	{
		return Fame(character, Items(character));
	}

	private uint Fame(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items)
	{
		ulong num = Cn110EquipmentWave2.EmblemFame(store.StarEmblems(character.AccountId, character.Id), Stackable, fameCatalog, (time ?? TimeProvider.System).GetUtcNow(), ItemsNeverExpire);
		byte[] array = store.EmblemResonanceSymbolsR1724(character.AccountId, character.Id);
		if (array != null)
		{
			if (SymbolFame != null)
			{
				num += SymbolFame.Fame(array);
			}
			else if (SymbolEmblemResonance != null && array.Length == SymbolEmblemResonanceCn115.SymbolsSize)
			{
				num += SymbolEmblemResonance.Catalog.TotalFame(array);
			}
		}
		if (SeasonFame != null)
		{
			num += SeasonFame.Fame(AccountExperience?.Invoke(character), character.Level);
		}
		num += OathReinforcementContributionR1790(character);
		num += Cn110FameSetR1722.Calculate(EquipmentPoints, items);
		ulong num2 = 0uL;
		PvfEquipmentRules.Rule rule = null;
		foreach (InventoryItemRecord item in items.Where((InventoryItemRecord i) =>
		{
			bool flag3 = i.Address.Space == 3;
			if (flag3)
			{
				short slot = i.Address.Slot;
				flag3 = (slot != 11 && slot != 33) || 1 == 0;
			}
			return flag3 || (i.Address == new ItemAddress(47, 200) && Rule(i.Item)?.Type == "[odd]" && OddMounts(i.Item).SequenceEqual(new PvfWeiyangOddCatalog.Mount[1] { PvfWeiyangOddCatalog.Mount.Real }, null) && CanPlaceOdd(character, i, i.Address)) || (IsQuickSlot(i.Address) && Rule(i.Item)?.Type == "[charm]");
		}))
		{
			PvfContentRecord source = content.FindEquipment(item.Item);
			if ((object)source == null || (!ItemsNeverExpire && Cn115ItemExpiration.IsExpired(item.State, null, (time ?? TimeProvider.System).GetUtcNow(), permanent: false)))
			{
				continue;
			}
			ulong num3 = _fame.GetOrAdd(item.Item, (uint _) => PvfFameCatalog.BaseValue(source, fameCatalog));
			byte[] fusion = item.Fusion;
			if (fusion != null && fusion.Length > 0)
			{
				try
				{
					InventoryItemRecord inventoryItemRecord = FusionItemSnapshot.Restore(item.Fusion);
					PvfContentRecord fusedSource = content.FindEquipment(inventoryItemRecord.Item);
					if (fusedSource != null)
					{
						num3 += _fame.GetOrAdd(inventoryItemRecord.Item, (uint _) => PvfFameCatalog.BaseValue(fusedSource, fameCatalog));
					}
				}
				catch (InvalidDataException)
				{
				}
			}
			num3 += fameCatalog?.EnchantmentValue(item, stackables) ?? 0;
			num3 += UpgradeFame(item, source);
			if (item.Address.Space == 3 && item.Sockets.Length == 30 && stackables != null)
			{
				for (int num4 = 2; num4 < 30; num4 += 6)
				{
					uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(item.Sockets.AsSpan(num4, 4));
					if (num5 != 0)
					{
						PvfContentRecord pvfContentRecord = stackables.FindStackable(num5);
						if ((object)pvfContentRecord != null)
						{
							num3 += PvfFameCatalog.BaseValue(pvfContentRecord, fameCatalog);
						}
					}
				}
			}
			if (item.Address == new ItemAddress(47, 200) && WeiyangFame != null)
			{
				num3 += WeiyangFame.OptionFame(source, item.State);
			}
			PvfSoleEquipmentCatalog.Rule rule2 = SoleEquipment?.Find(item.Item);
			if ((object)rule2 != null && item.State.Length == 212)
			{
				byte b = Math.Min(SoleEquipmentCn115.Quality(item.State), rule2.Maximum);
				num3 += ((fameCatalog != null && fameCatalog.TryPrecisionValue(item.Item, b, out var fame)) ? fame : rule2.Fame[b]);
			}
			PvfOptionSystemsCatalog optionSystems = OptionSystems;
			bool flag = optionSystems != null;
			if (!flag)
			{
				goto IL_042d;
			}
			rule = Rule(item.Item);
			bool flag2;
			if ((object)rule != null)
			{
				int minimumLevel = rule.MinimumLevel;
				if (minimumLevel == 105 || minimumLevel == 110)
				{
					flag2 = true;
					goto IL_04d7;
				}
			}
			flag2 = false;
			goto IL_04d7;
			IL_042d:
			if (flag && item.State.Length == 212)
			{
				num3 += optionSystems.Fame(rule.MinimumLevel, EquipmentOptionStateCn115.Experience(item.State));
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
			IL_04d7:
			flag = flag2;
			goto IL_042d;
		}
		return (uint)Math.Min(num + num2, 4294967295uL);
	}

	private uint UpgradeFame(InventoryItemRecord item, PvfContentRecord source)
	{
		if (!options.UpgradeFame.Enabled || item.State.Length != 212 || source.Sections.TryGetProperty("[fame value exclusion]", out var value))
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
		uint val2 = ((!source.Sections.TryGetProperty("[fame value exclusion]", out value) && PvfForgingCatalog.AllowsWeapon(source)) ? (fameCatalog?.ForgingValue(options.UpgradeFame, rule.MinimumLevel, rule.Type, EquipmentForgingCn115.Read(item.State)) ?? 0) : 0u);
		if (minimumLevel >= 115 && minimumLevel <= 119 && !source.Sections.TryGetProperty("[fame value exclusion]", out value))
		{
			val = PvfFameCatalog.NativeUpgradeValue115(minimumLevel, type, reinforcement, amplifyType >= 1 && amplifyType <= 4);
			int step = ((type == "[weapon]" && PvfForgingCatalog.AllowsWeapon(source)) ? (fameCatalog?.ForgingEquivalent(minimumLevel, EquipmentForgingCn115.Read(item.State)) ?? 0) : 0);
			val2 = PvfFameCatalog.NativeUpgradeValue115(minimumLevel, type, step, amplified: false);
		}
		if (minimumLevel < 115 && source.Sections.TryGetProperty("[rarity]", out value) && !source.Sections.TryGetProperty("[fame value exclusion]", out value))
		{
			uint rarity = PvfNpcShopCatalog.Scalar(source, "[rarity]");
			val = PvfFameCatalog.LegacyUpgradeValue(minimumLevel, rarity, type, reinforcement, amplifyType >= 1 && amplifyType <= 4);
			int step2 = ((type == "[weapon]" && PvfForgingCatalog.AllowsWeapon(source)) ? (fameCatalog?.ForgingEquivalent(minimumLevel, EquipmentForgingCn115.Read(item.State)) ?? 0) : 0);
			val2 = PvfFameCatalog.LegacyUpgradeValue(minimumLevel, rarity, type, step2, amplified: false);
		}
		return Math.Max(val, val2);
	}

	public bool IsClone(uint id)
	{
		return _clones.GetOrAdd(id, (uint item) =>
		{
			PvfContentRecord pvfContentRecord = content.FindEquipment(item);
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
		if (_ruleMisses.ContainsKey(id))
		{
			return null;
		}
		PvfContentRecord pvfContentRecord = content.FindEquipment(id);
		PvfEquipmentRules.Rule rule = (((object)pvfContentRecord == null) ? null : PvfEquipmentRules.Read(pvfContentRecord));
		if ((object)rule != null)
		{
			_rules.TryAdd(id, rule);
		}
		else
		{
			_ruleMisses.TryAdd(id, 0);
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
			where i.Address.Space != 254 && !IsExpiredNameTag(i)
			select i).ToArray();
	}

	internal Cn115StackGrantPlanner.Plan? PlanStackableReward(CharacterRecord character, uint item, uint count, bool allowCoupleTicket = false)
	{
		if (stackables == null || item == 0 || count == 0)
		{
			return null;
		}
		Cn115ShopInventory cn115ShopInventory = new Cn115ShopInventory(stackables, this, options);
		// 10002609 is a quest stackable. Permit this item only for wedding delivery.
		bool weddingTicket = allowCoupleTicket && item == 10002609;
		if (cn115ShopInventory.Reject(item, allowQuest: weddingTicket) != null)
		{
			return null;
		}
		PvfContentRecord pvfContentRecord = stackables.FindStackable(item);
		if (pvfContentRecord == null)
		{
			return null;
		}
		PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
		Cn115ShopInventory.SlotRange dest = Cn115ShopInventory.StackableDestination(AccountCommonItemsEnabled, options, item, rule);
		if (SqliteAccountCommonItemStore.IsAccountSpace(dest.Space))
		{
			IReadOnlyList<InventoryItemRecord> readOnlyList = (from i in store.AccountCommonItems(character.AccountId)
				where i.Address.Space == dest.Space
				select i).ToArray();
			if (!readOnlyList.Any((InventoryItemRecord i) => i.Item == item && (long)BinaryPrimitives.ReadUInt32LittleEndian(i.State.AsSpan(6)) + (long)count <= int.MaxValue) && readOnlyList.Count >= SqliteAccountCommonItemStore.MaximumSlot(dest.Space) + 1)
			{
				return null;
			}
		}
		IReadOnlyList<InventoryItemRecord> stored = Items(character);
		(uint, uint)[] rewards = new (uint, uint)[1] { (item, count) };
		int? avatarLastSlot = AvatarLastSlot(character);
		return cn115ShopInventory.Plan(stored, rewards, null, null, null, allowQuestItems: weddingTicket, null, avatarLastSlot);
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
				byte[] array = (equipmentOptions ?? PvfEquipmentOptions.Default).FillMissing(item.Item, item.State);
				if (Cn110InventorySortLocks.Worn(item.Address) && Cn110InventorySortLocks.Locked(array))
				{
					array = Cn110InventorySortLocks.Set(array, enabled: false);
				}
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
			if ((space != 0 && space != 7 && (uint)(space - 44) > 1u) || item.State.Length != 212 || (!ItemsNeverExpire && BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(56)) != 0))
			{
				continue;
			}
			PvfContentRecord pvfContentRecord = stackables.FindStackable(item.Item);
			if ((object)pvfContentRecord == null)
			{
				continue;
			}
			PvfDevilContractCatalog devilContracts = DevilContracts;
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
					DateTime? dateTime = rule.ExpirationLocal ?? (rule.MonthlyDeletion ? new DateTime?(Cn115ItemExpiration.NextMonthlyDeletion((time ?? TimeProvider.System).GetUtcNow().ToOffset(TimeSpan.FromHours(8)).DateTime)) : ((DateTime?)null));
					if (!ItemsNeverExpire)
					{
						dateTime = Cn110WeeklyEquipmentExpiry.Deadline(pvfContentRecord, dateTime, (time ?? TimeProvider.System).GetUtcNow());
					}
					if (ItemsNeverExpire ? Cn115ItemExpiration.MarkPermanent(array, dateTime.HasValue) : Cn115ItemExpiration.FillMissing(array, dateTime))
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

	public bool ApplyOrdinaryReward(CharacterRecord character, string key, uint experience, byte level, uint gold, InventoryGrant? item = null, AdventureCheckpoint? adventure = null, QuestMaterialPlan? materials = null, CharacterFatigueConsumption? fatigue = null)
	{
		return store.ApplyDungeonReward(character.AccountId, character.Id, key, character.Experience, experience, level, gold, item, materials?.Grant.NewItems, materials?.Grant.Updates, adventure, materials?.Inventory, materials?.Quests, 0u, null, fatigue);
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

	public bool ApplyCardReward(CharacterRecord character, string key, uint gold, uint price, Cn115StackGrantPlanner.Plan plan, IReadOnlyList<InventoryItemRecord> expected, DevilContractUse? devilUse = null, SpecialDungeonMail? mail = null)
	{
		return store.ApplyDungeonReward(character.AccountId, character.Id, key, character.Experience, 0u, character.Level, gold, null, plan.NewItems, plan.Updates, null, expected, null, price, devilUse, null, mail);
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
		PvfContentRecord groundItem = stackables?.FindStackable(item);
		if (groundItem == null)
		{
			throw new InvalidDataException($"Missing ground material {item}");
		}
		byte[] array = new byte[212];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), item);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), count);
		// Frozen drops are verified byte-for-byte on pickup. Set the deadline before freezing.
		if (ItemsNeverExpire && DevilContracts?.QuestHelpers.Contains(item) != true &&
			(groundItem.Sections.TryGetProperty("[expiration date]", out _) ||
			 groundItem.Sections.TryGetProperty("[fatiguetime monthly delete]", out _)))
			Cn115ItemExpiration.MarkPermanent(array, dated: true);
		return array;
	}

	public GroundPickup? PlanGroundPickup(CharacterRecord character, byte[] core, MailAttachment? preserved = null)
	{
		Cn110GroundInstance.Require(core, preserved);
		if (core.Length != 212)
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2));
		if ((object)Rule(num) != null)
		{
			Cn115ShopInventory cn115ShopInventory = new Cn115ShopInventory(stackables ?? content, this, options);
			IReadOnlyList<InventoryItemRecord> stored = Items(character);
			_003C_003Ez__ReadOnlySingleElementList<(uint, uint)> rewards = new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num, 1u));
			_003C_003Ez__ReadOnlySingleElementList<MailAttachment> preserved2 = new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(preserved ?? new MailAttachment(num, 1u, core, Array.Empty<byte>(), Array.Empty<byte>()));
			int? avatarLastSlot = AvatarLastSlot(character);
			Cn115StackGrantPlanner.Plan plan = cn115ShopInventory.Plan(stored, rewards, null, preserved2, null, allowQuestItems: false, null, avatarLastSlot);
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
			Cn115ShopInventory cn115ShopInventory2 = new Cn115ShopInventory(stackables, this, options);
			IReadOnlyList<InventoryItemRecord> stored2 = Items(character);
			_003C_003Ez__ReadOnlySingleElementList<(uint, uint)> rewards2 = new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num, 1u));
			_003C_003Ez__ReadOnlySingleElementList<MailAttachment> preserved3 = new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(preserved ?? new MailAttachment(num, 1u, core, Array.Empty<byte>(), Array.Empty<byte>()));
			int? avatarLastSlot = AvatarLastSlot(character);
			Cn115StackGrantPlanner.Plan plan2 = cn115ShopInventory2.Plan(stored2, rewards2, null, preserved3, null, allowQuestItems: false, null, avatarLastSlot);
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
		Cn115StackGrantPlanner.Plan plan3 = new Cn115ShopInventory(stackables, this, options).Plan(Items(character), new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num, num2)), null, new _003C_003Ez__ReadOnlySingleElementList<MailAttachment>(preserved ?? new MailAttachment(num, num2, core, Array.Empty<byte>(), Array.Empty<byte>())), null, allowQuestItems: true, null, AvatarLastSlot(character), quickSlotFallback: true);
		if ((object)plan3 == null)
		{
			return null;
		}
		short? num3 = GroundDestination(plan3, options.ShopConsumableFirstSlot, options.ShopConsumableLastSlot);
		if (num3.HasValue)
		{
			return new GroundPickup(plan3, num3.Value);
		}
		return null;
	}

	public bool ReturnPlayerDrop(CharacterRecord character, PlayerDrop drop, out ushort slot)
	{
		var item = drop.Attachment;
		slot = 0;
		if (SqliteAccountMaterialStore.Contains(item.Item))
		{
			slot = checked((ushort)(363 + SqliteAccountMaterialStore.ItemIds.ToList().IndexOf(item.Item)));
			return store.ReturnSharedDrop(character, drop);
		}
		var pickup = PlanGroundPickup(character, item.State, item);
		if (pickup == null) return false;
		slot = checked((ushort)pickup.Slot);
		return store.ApplyDungeonReward(character.AccountId, character.Id, drop.Receipt, character.Experience, 0,
			character.Level, 0, null, pickup.Plan.NewItems, pickup.Plan.Updates, playerDrop: drop);
	}

	internal void RecoverPlayerDrops(CharacterRecord character)
	{
		foreach (var drop in store.PendingDrops(character))
		{
			// A full compartment or a changed PVF must not block the next login or erase escrow.
			try { ReturnPlayerDrop(character, drop, out _); }
			catch (Exception e) when (e is InvalidDataException or ArgumentException or OverflowException) { }
		}
	}

	public bool ApplyGroundPickup(CharacterRecord character, string key, uint gold, GroundPickup? pickup, AdventureCheckpoint? adventure = null)
	{
		return store.ApplyDungeonReward(character.AccountId, character.Id, key, character.Experience, 0u, character.Level, gold, null, pickup?.Plan.NewItems, pickup?.Plan.Updates, adventure);
	}

	public bool EnsureStartingEquipment(CharacterRecord character)
	{
		PvfGameContent current = PvfGameContent.Current;
		checked
		{
			if (current != null)
			{
				InventoryGrant[] array = (from g in Cn110StartingEquipment.For(current).Read(character)
					where CanWearAtStart(character, g.Item, g.Slot)
					select new InventoryGrant(g.Item, new ItemAddress(3, g.Slot), NewItemState(g.Item, 999999995u))).ToArray();
				if (array.Length != 0)
				{
					return store.GrantOnce(character.AccountId, character.Id, "pvf-starting-equipment-v1", array, 0, 9, (short)options.EquipmentBagLastSlot, missingStartingGear: true);
				}
				return true;
			}
			InventoryGrant[] array2 = new (short, uint)[6]
			{
				(12, 101030782u),
				(14, 400080184u),
				(15, 400180181u),
				(16, 400130181u),
				(17, 400280186u),
				(18, 400230179u)
			}.Where(((short Slot, uint Item) item) => CanWearAtStart(character, item.Item, item.Slot)).Select(((short Slot, uint Item) item) => new InventoryGrant(item.Item, new ItemAddress(3, item.Slot), NewItemState(item.Item, 999999995u))).ToArray();
			if (array2.Length == 0)
			{
				return true;
			}
			return store.GrantOnce(character.AccountId, character.Id, "slayer-starting-equipment-v1", array2, 0, 9, (short)options.EquipmentBagLastSlot);
		}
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

	public bool FitsSubWeapon(CharacterRecord character, uint item)
	{
		// 只有流浪武士（女鬼剑士第 4 转职，含觉醒）可以装备副武器，且副武器只能是光剑。
		if (character.Job != 11 || character.Growth != 4)
		{
			return false;
		}
		PvfContentRecord? equipment = content.FindEquipment(item);
		if (equipment == null)
		{
			return false;
		}
		string[] parts = equipment.Path.Replace('\\', '/').ToLowerInvariant().Split('/');
		int at = Array.IndexOf(parts, "weapon");
		return at >= 0 && at + 1 < parts.Length && parts[at + 1] == "beamsword";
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
		return NewItemState(id, quality, (byte[] core) => (equipmentOptions ?? PvfEquipmentOptions.Default).FillMissing(id, core));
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

	internal bool PackageAvatarHasFixedOption(uint id)
	{
		PvfContentRecord pvfContentRecord = content.FindEquipment(id);
		if (pvfContentRecord != null)
		{
			return PvfAvatarOptions.HasNoSelection(pvfContentRecord, avatarAbilities);
		}
		return false;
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
		if ((rule.Type == "[name tag]" || (address.Space == 3 && shape == TownEquipmentCn115.Shape.Avatar)) && !ItemsNeverExpire && Cn115ItemExpiration.IsExpired(item.State, null, (time ?? TimeProvider.System).GetUtcNow(), permanent: false))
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
				return address.Slot <= AvatarLastSlot(character);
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
				if (address.Slot == Cn115EquipmentSlots.SubWeapon && !FitsSubWeapon(character, item.Item))
				{
					return false;
				}
				string type = rule.Type;
				if ((type == "[oath]" || type == "[primer]") && (character.Level < 115 || !Cn115EquipmentSlots.PrimerFits(address.Slot, rule.Type, PvfNpcShopCatalog.Scalar(content.FindEquipment(item.Item), "[rarity]"))))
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
		if (operationKey != null)
		{
			return MoveWithResponse(character, move, operationKey) != null;
		}
		return MoveExact(character, move, null);
	}

	public byte[]? MoveWithResponse(CharacterRecord character, ItemMoveCn115.Request move, string operationKey)
	{
		bool wornFirst = move.Bag == 3 && move.Item != 0 && move.OtherBag == 0 && move.OtherItem == 0;
		bool flag = move.OtherBag == 3 && move.OtherItem != 0 && move.Bag == 0 && move.Item == 0;
		short num = (wornFirst ? move.OtherSlot : move.Slot);
		byte[] trailer = Convert.FromHexString(options.EquipmentMoveTrailerHex);
		if ((wornFirst | flag) && move.AppearanceFlag == 0 && move.Count <= 1 && num >= 9 && num <= options.EquipmentBagLastSlot)
		{
			ItemAddress worn = new ItemAddress(3, wornFirst ? move.Slot : move.OtherSlot);
			uint item = (wornFirst ? move.Item : move.OtherItem);
			return store.UnequipToBag(character.AccountId, character.Id, worn, item, new ItemAddress(0, num), checked((short)options.EquipmentBagLastSlot), (InventoryItemRecord row, ItemAddress address) => CanPlace(character, row, address), operationKey, ItemMoveCn115.BuildRequest(move), (short slot) => ItemMoveCn115.BuildSuccess(wornFirst ? move with
			{
				OtherSlot = slot
			} : move with
			{
				Slot = slot
			}, trailer), ProjectSortLockAndSeal);
		}
		if (!MoveExact(character, move, operationKey))
		{
			return null;
		}
		return ItemMoveCn115.BuildSuccess(move, trailer);
	}

	private bool MoveExact(CharacterRecord character, ItemMoveCn115.Request move, string? operationKey)
	{
		ItemAddress left = new ItemAddress(move.Bag, move.Slot);
		ItemAddress right = new ItemAddress(move.OtherBag, move.OtherSlot);
		if (IsOrdinaryEquipmentMove(move) && (move.Item == 0 || Rule(move.Item) != null) && (move.OtherItem == 0 || Rule(move.OtherItem) != null))
		{
			return Swap();
		}
		if (operationKey != null && (object)store.FindUse(character.AccountId, character.Id, operationKey, ItemMoveCn115.BuildRequest(move)) != null)
		{
			return true;
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList = Items(character);
		InventoryItemRecord inventoryItemRecord = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == left);
		InventoryItemRecord inventoryItemRecord2 = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == right);
		if (move.Count != 0)
		{
			bool flag;
			if ((object)inventoryItemRecord != null)
			{
				flag = !WholeSource(inventoryItemRecord);
			}
			else
			{
				if (move.Count != 1 || (object)inventoryItemRecord2 == null)
				{
					goto IL_0369;
				}
				flag = (object)Rule(inventoryItemRecord2.Item) == null;
			}
			if (flag)
			{
				goto IL_0369;
			}
		}
		if (move.Bag == 1 && move.OtherBag == 3 && (object)inventoryItemRecord != null && (object)inventoryItemRecord2 != null && IsClone(inventoryItemRecord2.Item))
		{
			if (move.AppearanceFlag == 1 && move.Item == 0 && move.OtherItem == inventoryItemRecord.Item)
			{
				return store.SetAvatarAppearanceOnce(character.AccountId, character.Id, inventoryItemRecord2.Instance, inventoryItemRecord.Instance, clear: true, (InventoryItemRecord original, InventoryItemRecord look) => original.Address == right && look.Address == left && look.Item == move.OtherItem && IsClone(original.Item) && !IsClone(look.Item) && Rule(original.Item)?.Type == Rule(look.Item)?.Type, operationKey, ItemMoveCn115.BuildRequest(move), ItemMoveCn115.BuildSuccess(move, Convert.FromHexString(options.EquipmentMoveTrailerHex)));
			}
			if (move.AppearanceFlag == 0 && move.Item == inventoryItemRecord.Item && move.OtherItem == inventoryItemRecord2.Item && !IsClone(inventoryItemRecord.Item))
			{
				return store.SetAvatarAppearanceOnce(character.AccountId, character.Id, inventoryItemRecord2.Instance, inventoryItemRecord.Instance, clear: false, (InventoryItemRecord original, InventoryItemRecord look) => original.Address == right && look.Address == left && original.Item == move.OtherItem && look.Item == move.Item && IsClone(original.Item) && !IsClone(look.Item) && CanPlace(character, look, right) && Rule(original.Item)?.Type == Rule(look.Item)?.Type, operationKey, ItemMoveCn115.BuildRequest(move), ItemMoveCn115.BuildSuccess(move, Convert.FromHexString(options.EquipmentMoveTrailerHex)));
			}
		}
		if (move.AppearanceFlag != 0)
		{
			return false;
		}
		return Creatures?.TryHatchOnEquip(character, move, readOnlyList, operationKey) ?? Swap();
		IL_0369:
		return false;
		bool Swap()
		{
			return store.Swap(character.AccountId, character.Id, left, move.Item, right, move.OtherItem, (InventoryItemRecord item, ItemAddress address) => (move.Count == 0 || item.Address != left || WholeSource(item)) && CanPlaceMovedItem(character, item, address), operationKey, (operationKey == null) ? null : ItemMoveCn115.BuildRequest(move), (operationKey == null) ? null : ItemMoveCn115.BuildSuccess(move, Convert.FromHexString(options.EquipmentMoveTrailerHex)), InheritAvatarAppearance, ProjectSortLockAndSeal, move.Bag == 1 && move.OtherBag == 1, ValidateWornUniqueness);
		}
		bool ValidateWornUniqueness(IReadOnlyList<InventoryItemRecord> wornAfter)
		{
			HashSet<uint> hashSet = new HashSet<uint>();
			HashSet<string> hashSet2 = new HashSet<string>(StringComparer.Ordinal);
			foreach (InventoryItemRecord item in wornAfter)
			{
				PvfEquipmentRules.Rule rule = Rule(item.Item);
				if (rule != null && rule.Type == "[amalgamation stone]")
				{
					if (!hashSet.Add(item.Item))
					{
						return false;
					}
					PvfContentRecord pvfContentRecord = Equipment(item.Item);
					if (pvfContentRecord != null && pvfContentRecord.Sections.TryGetProperty("[amalgamation part]", out var value) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() >= 1 && value[0].ValueKind == JsonValueKind.Array && value[0].GetArrayLength() >= 1 && value[0][0].ValueKind == JsonValueKind.String)
					{
						string text = value[0][0].GetString();
						if (!string.IsNullOrEmpty(text) && !hashSet2.Add(text))
						{
							return false;
						}
					}
				}
			}
			return true;
		}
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
			if ((fusion == null || fusion.Length == 0) && BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == item.Item)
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
		return Worn(character, Items(character));
	}

	public TownSlayerStatsCn115.OddItem[] WornOdds(CharacterRecord character)
	{
		return WornOdds(character, Items(character));
	}

	private TownSlayerStatsCn115.OddItem[] WornOdds(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items)
	{
		return (from item in items
			where item.Address.Space == 47 && item.Address.Slot >= 200 && item.Address.Slot <= 208 && item.State.Length == 212 && item.Item != 0 && item.Item != uint.MaxValue && Rule(item.Item)?.Type == "[odd]"
			orderby item.Address.Slot
			select new TownSlayerStatsCn115.OddItem(checked((byte)item.Address.Slot), item.Item, item.State.AsSpan(128, 16).ToArray())).ToArray();
	}

	private byte[][] Worn(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, bool transient = false)
	{
		byte[] suffix = Convert.FromHexString(options.EquipmentStateSuffixHex);
		if (suffix.Length != 151)
		{
			throw new InvalidDataException("Invalid configured equipment suffix");
		}
		var links = transient ? null : store.AppearanceLinks(character.AccountId, character.Id);
		if (!transient && Creatures != null)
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
			if (links != null && links.TryGetValue(item.Instance, out var linked))
			{
				InventoryItemRecord inventoryItemRecord = items.FirstOrDefault((InventoryItemRecord i) => i.Instance == linked);
				if ((object)inventoryItemRecord != null)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(24), inventoryItemRecord.Item);
				}
			}
			TownEquipmentCn115.Shape shape = Shape(item.Item);
			return TownEquipmentCn115.Build(new TownEquipmentCn115.Item[1]
			{
				new TownEquipmentCn115.Item(array, (shape == TownEquipmentCn115.Shape.Avatar) ? item.Sockets : null, (shape == TownEquipmentCn115.Shape.Avatar) ? item.Auxiliary : null, (shape == TownEquipmentCn115.Shape.Creature) ? new byte[5] : null, EquipmentInstanceCn115.ProjectChronicles(item.State), item.State.AsSpan(56, 4).ToArray(), Array.Empty<byte[]>(), EquipmentInstanceCn115.ProjectState(item.State, suffix), MagicSealCn115.Read(item.State), (MagicSealCn115.Read(item.State).Length == 0) ? null : item.State.AsSpan(81, (item.State[82] == byte.MaxValue) ? 2 : 6).ToArray())
			});
		}).ToArray();
	}

	internal DNF115CN.Pvf.PvfDocuments? DocumentsForEnchant => stackables?.Runtime ?? content.Runtime;
	public Func<CharacterRecord, uint>? SelectedWeaponLook { get; set; }
	public Cn115Skins? WeaponSkins { get; set; }

	public TownSlayerEntityCn115.Equipment[] Appearance(CharacterRecord character)
	{
		return Appearance(character, Items(character));
	}

	private const uint ClearWeaponAvatar = 401600052;

	private TownSlayerEntityCn115.Equipment[] Appearance(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, bool transient = false, bool skipTownLook = false, bool roster = false)
	{
		var links = transient ? null : store.AppearanceLinks(character.AccountId, character.Id);
		uint weaponLook = !transient && items.Any(i => i.Address == new ItemAddress(3, 12))
			? SelectedWeaponLook?.Invoke(character) ?? 0 : 0;
		bool shield = character.Job == 12;
		return items.Where((InventoryItemRecord i) =>
		{
			// Only the roster preview may omit an avatar. The actual equipped list must keep slot 10.
			if (roster && weaponLook != 0 && i.Address.Slot == 10) return false;
			bool flag = i.Address.Space == 3;
			if (flag)
			{
				bool flag2 = i.Address.Slot <= 13;
				if (!flag2)
				{
					flag2 = (uint)(i.Address.Slot - 27) <= 4u;
				}
				flag = flag2 || (i.Address.Slot == Cn115EquipmentSlots.SubWeapon && (shield || FitsSubWeapon(character, i.Item)));
			}
			return flag;
		}).Select((InventoryItemRecord item) =>
		{
			byte[] array = new byte[26];
			InventoryItemRecord? lookSource = null;
			if (links != null && links.TryGetValue(item.Instance, out var look))
			{
				InventoryItemRecord inventoryItemRecord = items.FirstOrDefault((InventoryItemRecord i) => i.Instance == look);
				if ((object)inventoryItemRecord != null && ValidCloneSource(item, inventoryItemRecord))
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), inventoryItemRecord.Item);
					lookSource = inventoryItemRecord;
				}
			}
			bool avatar = Shape(item.Item) == TownEquipmentCn115.Shape.Avatar;
			if (!avatar)
			{
				array[0] = (byte)(EquipmentEnhancementCn115.Read(item.State).Reinforcement << 1);
			}
			byte[] appearance = (lookSource ?? item).Auxiliary;
			byte[] data = new byte[4];
			if (avatar && appearance != null && appearance.Length != 0)
			{
				Array.Copy(appearance, data, Math.Min(4, appearance.Length));
			}
			uint visibleItem = item.Address.Slot == 12 && weaponLook != 0 ? weaponLook : item.Item;
			if (!skipTownLook && weaponLook != 0 && item.Address.Slot == 10)
			{
				// Ordinary avatars ignore the visual source. Use a clear template only in the town preview.
				if (!IsClone(item.Item) && Rule(ClearWeaponAvatar) is { Type: "[weapon avatar]" } clear &&
				    clear.Jobs.Contains("[all]") && IsClone(ClearWeaponAvatar))
					visibleItem = ClearWeaponAvatar;
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), weaponLook);
			}
			return new TownSlayerEntityCn115.Equipment(checked((byte)item.Address.Slot), visibleItem, data, array);
		}).ToArray();
	}
	public CharacterRosterCn115.Equipment[] RosterAppearance(CharacterRecord character)
	{
		return (from appearance in Appearance(character, Items(character), skipTownLook: true, roster: true)
			select new CharacterRosterCn115.Equipment(appearance.Slot, appearance.ItemId, appearance.Data, appearance.Tail)).ToArray();
	}

	public byte[] EntityTail(CharacterRecord character)
	{
		DateTimeOffset now = (time ?? TimeProvider.System).GetUtcNow();
		byte[] tail = StarEmblemCn115.Apply(Convert.FromHexString(options.TownEntityTailHex), (from s in store.StarEmblems(character.AccountId, character.Id).Where((StarEmblemRecord s) =>
			{
				PvfContentRecord pvfContentRecord = Stackable(s.Item);
				return (object)pvfContentRecord != null && !Cn115ItemExpiration.IsExpired(s.State, PvfStackableInventoryRules.Read(pvfContentRecord).ExpirationLocal, now, ItemsNeverExpire);
			})
			select new StarEmblemCn115.Entry(s.Group, s.Slot, s.Item)).ToArray());
		if (SymbolEmblemResonance != null)
		{
			tail = StarEmblemCn115.ApplyEntityTail(tail, SymbolEmblemResonance.ReadSymbols(character));
		}
		else
		{
			byte[]? storedSymbols = store.EmblemResonanceSymbolsR1724(character.AccountId, character.Id);
			if (storedSymbols != null && storedSymbols.Length == SymbolEmblemResonanceCn115.SymbolsSize)
			{
				tail = StarEmblemCn115.ApplyEntityTail(tail, storedSymbols);
			}
		}
		tail = OdysseyIdentityCn115.Entity(tail, character.IsOdyssey);
		if (BlackDiamond != null)
		{
			tail = BlackDiamondCn115.Entity(tail, BlackDiamond.Active(character.AccountId));
		}
		tail = NameTagEntity(character, tail);
		tail = Creatures?.WorldAppearance(character, tail) ?? tail;
		GuildIdentityCn115.Entry entry = GuildEntityIdentity?.Invoke(character);
		if ((object)entry != null && entry.GuildId != 0)
		{
			tail = GuildIdentityCn115.Apply(tail, entry.GuildId, entry.NameBytes, entry.Mark, entry.Rank, entry.Emblem);
		}
		tail = ExpertJobs?.ProjectTail(character, tail) ?? tail;
		tail = AccountItems?.ProjectMood(character, tail) ?? tail;
		tail = Disguises?.Project(character, tail) ?? tail;
		if (SeasonLevel != null)
		{
			tail = SeasonLevelCn115.ApplyEntityTail(tail, SeasonLevel.CurrentLevel(character));
		}
		return tail;
	}

	public byte[] EntityTail(CharacterRecord character, byte serverNo)
	{
		return ApplyEntityTailServerNo(EntityTail(character), serverNo);
	}

	public static byte[] ApplyEntityTailServerNo(byte[] tail, byte serverNo)
	{
		int offset = checked(99 + CreatureWorldCn115.VariableOffset(tail));
		byte normalized = Cn115NativeGuildService.NormalizeServerNo(serverNo);
		if (tail[offset] == normalized)
		{
			return tail;
		}
		byte[] array = (byte[])tail.Clone();
		array[offset] = normalized;
		return array;
	}

	public byte[] EntityState(CharacterRecord character)
	{
		return EntityState(character, Fame(character));
	}

	private byte[] EntityState(CharacterRecord character, uint fame)
	{
		byte[] array = FameStateCn115.Entity(Convert.FromHexString(options.TownEntityStateHex), fame);
		array = RosterUnlocks?.ProjectEntity(character.AccountId, character.Id, array, character.Level) ?? array;
		array = ArtifactAvatars?.Project(character, array) ?? array;
		if (Achievements != null && array.Length >= 146)
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(142), Achievements.Reputation(character.AccountId));
		if (MarriageState != null && array.Length >= 29)
		{
			var marriage = MarriageState(character);
			array[23] = marriage.State;
			array[24] = marriage.Ring;
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(25), marriage.Decoration);
		}
		if (ExplorerName != null && array.Length >= 55)
		{
			byte[]? name = ExplorerName(character);
			array.AsSpan(39, 16).Clear();
			if (name != null) name.AsSpan(0, Math.Min(16, name.Length)).CopyTo(array.AsSpan(39));
		}
		return array;
	}

	public byte[] BuildAppearance(GameConnectionState connection, CharacterRecord character)
	{
		return BuildAppearance(connection, character, null, null);
	}

	private byte[] BuildAppearance(GameConnectionState connection, CharacterRecord character, IReadOnlyList<InventoryItemRecord>? items, uint? fame)
	{
		var visual = Appearance(character, items ?? Items(character));
		if (Cn115ArtifactAvatars.InTown(connection)) visual = TownArtifactAppearance(character, visual, out _);
		byte[] array = TownSlayerEntityCn115.Build(new TownSlayerEntityCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, EntityState(character, fame ?? Fame(character)), checked((ushort)character.Id), character.NameBytes, new byte[5]
		{
			character.Job,
			AwakeningCn115.PackGrowth(character.Growth, character.Awakening),
			character.Level,
			0,
			0
		}, visual, EntityTail(character, connection.Cn115ServerNo)));
		return Cn115PacketCipher.BuildOp2(connection.Cn115KeyMaterial, array, compressed: true);
	}

	public byte[][] BuildRefresh(GameConnectionState connection, CharacterRecord character)
	{
		IReadOnlyList<InventoryItemRecord> items = Items(character);
		uint value = Fame(character, items);
		byte[][] array = new byte[2][]
		{
			BuildAppearance(connection, character, items, value),
			BuildStats(connection, character, items, value)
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
		return BuildStats(connection, character, null, null);
	}

	public byte[] BuildInspectMode3(GameConnectionState connection, CharacterRecord character)
	{
		byte[]? cn115KeyMaterial = connection.Cn115KeyMaterial;
		byte[] array = TownSlayerStatsCn115.BuildInspectMode3(BuildStatsBody(connection, character, null, null, out var _, out var _), Shape);
		return Cn115PacketCipher.BuildOp2(cn115KeyMaterial, array, compressed: true);
	}

	private byte[] BuildStats(GameConnectionState connection, CharacterRecord character, IReadOnlyList<InventoryItemRecord>? items, uint? refreshFame)
	{
		byte[]? cn115KeyMaterial = connection.Cn115KeyMaterial;
		byte[] array = TownSlayerStatsCn115.Build(BuildStatsBody(connection, character, items, refreshFame, out var explorerLevelSent, out var appliedGuildBonus), Shape);
		if (connection.Session.SelectedCharacterId == character.Id)
		{
			connection.ExplorerLevelSent = explorerLevelSent;
			connection.LastGuildCombatBonusSent = (character.Id, appliedGuildBonus);
		}
		return Cn115PacketCipher.BuildOp2(cn115KeyMaterial, array, compressed: true);
	}

	private TownSlayerStatsCn115.Body BuildStatsBody(GameConnectionState connection, CharacterRecord character, IReadOnlyList<InventoryItemRecord>? items, uint? refreshFame, out uint? explorerLevelSent, out Cn110GuildCombatBonus appliedGuildBonus)
	{
		byte[] array = Convert.FromHexString(options.TownStatsFooterHex);
		explorerLevelSent = ExplorerLevel?.Invoke(character);
		if (explorerLevelSent.HasValue)
		{
			uint valueOrDefault = explorerLevelSent.GetValueOrDefault();
			array = ExplorerEffectCn115.Footer(array, valueOrDefault);
		}
		uint fame = refreshFame ?? Fame(character);
		byte[] skills = Convert.FromHexString(options.TownSkillsHex);
		if (skills.Length % 3 != 0)
		{
			throw new InvalidDataException("Invalid configured skill rows");
		}
		byte[][] skills2 = (from i in Enumerable.Range(0, skills.Length / 3)
			select skills.AsSpan(i * 3, 3).ToArray()).ToArray();
		byte[] combat = BuildCombatVector(character, out appliedGuildBonus);
		IReadOnlyList<InventoryItemRecord> items2 = items ?? Items(character);
		byte[] statsState = EquipmentSlotLocksCn115.Stats(FameStateCn115.Stats(Convert.FromHexString(options.TownStatsStateHex), fame), character.EquipmentSlots);
		OathSelection?.ApplyStatsState(character, statsState, items2);
		return checked(new TownSlayerStatsCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, statsState, (ushort)character.Id, (ulong)character.Experience, combat, EquipmentSlotLocksCn115.ExtraEquipment(character.EquipmentSlots), Worn(character, items2), NameTagStats(character), new byte[8], byte.MaxValue, Skills?.Stats(character) ?? new TownSlayerStatsCn115.SkillPage[2]
		{
			new TownSlayerStatsCn115.SkillPage(skills2, new byte[53]),
			new TownSlayerStatsCn115.SkillPage(skills2, new byte[53])
		}, Creatures?.WornLevel(character) ?? 0, Array.Empty<byte[]>(), array, WornOdds(character, items2)));
	}

	public byte[] BuildCombatVector(CharacterRecord character, out Cn110GuildCombatBonus bonus)
	{
		Cn110GuildCombatBonus guild = GuildCombatBonus?.Invoke(character) ?? Cn110GuildCombatBonus.Zero;
		Cn110GuildCombatBonus dungeon = DungeonCombatBonus?.Invoke(character) ?? Cn110GuildCombatBonus.Zero;
		bonus = guild.Combine(dungeon);
		return (CharacterStats ?? PvfCharacterStats.Default).Build(character, Convert.FromHexString(options.TownCombatHex), bonus);
	}

	public async Task SyncGuildCombatBonusIfChangedAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		if (GuildCombatBonus == null && DungeonCombatBonus == null)
		{
			return;
		}
		var identity = connection.Session.ReadIdentity();
		if (identity.Account != character.AccountId || identity.Character != character.Id ||
			!connection.Session.Owns(identity) || connection.StreamBroken || connection.Disconnected.IsCancellationRequested)
		{
			return;
		}
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		if (cn115KeyMaterial == null || cn115KeyMaterial.Length != 334)
		{
			return;
		}
		Cn110GuildCombatBonus other = (GuildCombatBonus?.Invoke(character) ?? Cn110GuildCombatBonus.Zero)
			.Combine(DungeonCombatBonus?.Invoke(character) ?? Cn110GuildCombatBonus.Zero);
		(long, Cn110GuildCombatBonus)? lastGuildCombatBonusSent = connection.LastGuildCombatBonusSent;
		if (lastGuildCombatBonusSent.HasValue)
		{
			(long, Cn110GuildCombatBonus) valueOrDefault = lastGuildCombatBonusSent.GetValueOrDefault();
			if (valueOrDefault.Item1 == character.Id && valueOrDefault.Item2.EqualsStats(other))
			{
				return;
			}
		}
		connection.TrackCharacterProjection();
		byte[] array = BuildStats(connection, character);
		if (!connection.Session.Owns(identity) || connection.StreamBroken || connection.Disconnected.IsCancellationRequested)
		{
			return;
		}
		await connection.Sink.SendAsync(array, "CN115 guild combat buff stats sync", ct);
		if (OathSelection != null && connection.Session.Owns(identity) && !connection.StreamBroken && !connection.Disconnected.IsCancellationRequested)
		{
			await OathSelection.SendAsync(connection, character, ct);
		}
	}

	public async Task RefreshAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, bool includeBuffSwap = true, bool includeOath = true)
	{
		connection.TrackCharacterProjection();
		byte[][] frames = BuildRefresh(connection, character);
		await SendAvatarSourcePositionsAsync(connection, character, ct);
		await connection.Sink.SendAsync(frames[0], "CN115 saved equipment appearance", ct);
		await connection.Sink.SendAsync(frames[1], "CN115 saved equipment stats", ct);
		if (WeaponSkins != null) await WeaponSkins.RestoreWeaponAsync(connection, character, ct);
		if (frames.Length == 3)
		{
			await connection.Sink.SendAsync(frames[2], "CN115 restore scene state after equipment refresh", ct);
		}
		if (Creatures != null)
		{
			await Creatures.SendGrowthAsync(connection, character, ct);
		}
		if (includeOath && OathSelection != null)
		{
			await OathSelection.SendAsync(connection, character, ct);
		}
		if (includeBuffSwap && BuffSwap != null)
		{
			await BuffSwap.SendAsync(connection, character, force: false, ct);
		}
		if (FameMaximum != null)
		{
			byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
			if (cn115KeyMaterial != null && cn115KeyMaterial.Length == 334)
			{
				byte[] array = Cn115FameMaximumWire.BuildForCharacter(this, FameMaximum, character);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2257, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 2257, array, encrypt: true)), "CN115 refreshed fame maximum", ct);
			}
		}
	}

	public byte[][] BuildBags(GameConnectionState connection, CharacterRecord character, IReadOnlyList<InventoryItemRecord>? owned = null, uint? gold = null)
	{
		return BuildBags(connection, character, owned, gold, mainBagOnly: false);
	}

	private byte[][] BuildBags(GameConnectionState connection, CharacterRecord character, IReadOnlyList<InventoryItemRecord>? owned, uint? gold, bool mainBagOnly, byte[]? onlySpaces = null)
	{
		IReadOnlyList<InventoryItemRecord> readOnlyList = owned ?? Items(character);
		QuestAdventureState questAdventure = connection.QuestAdventure;
		if (questAdventure != null && questAdventure.Clear)
		{
			IReadOnlyDictionary<uint, uint> freeRetryCosts = questAdventure.FreeRetryCosts;
			if (freeRetryCosts != null)
			{
				Cn110TunerBattle tunerBattle = questAdventure.TunerBattle;
				if (tunerBattle != null)
				{
					List<Cn110TunerBattle.Participant> members = tunerBattle.Members;
					if (members != null && members.Count == 1 && tunerBattle.Members[0].Current && tunerBattle.Members[0].Player.Id == character.Id)
					{
						readOnlyList = RetryBagView(readOnlyList, freeRetryCosts);
					}
				}
			}
		}
		if (Creatures != null)
		{
			readOnlyList = Creatures.Project(character, readOnlyList);
		}
		if (!mainBagOnly && onlySpaces == null && AccountCommonItemsEnabled)
		{
			InventoryItemRecord[] filteredCharItems = readOnlyList.Where((InventoryItemRecord i) => !SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space)).ToArray();
			IReadOnlyList<InventoryItemRecord> readOnlyList3 = store.AccountCommonItems(character.AccountId);
			int num = 0;
			InventoryItemRecord[] array = new InventoryItemRecord[filteredCharItems.Length + readOnlyList3.Count];
			foreach (InventoryItemRecord item2 in filteredCharItems)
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
		byte[] array2;
		if (onlySpaces != null)
		{
			array2 = onlySpaces;
		}
		else if (mainBagOnly)
		{
			array2 = new byte[1];
		}
		else
		{
			array2 = (AccountCommonItemsEnabled ? new byte[8] { 0, 1, 7, 36, 44, 45, 47, 48 } : new byte[6] { 0, 1, 7, 36, 47, 48 });
		}
		foreach (byte space in array2)
		{
			HashSet<short> seenSlots = new HashSet<short>();
			if (space == 0)
			{
				seenSlots.Add(0);
			}
			InventoryListCn115.Item[] array3 = readOnlyList.Where((InventoryItemRecord inventoryItemRecord) =>
			{
				if (inventoryItemRecord.Address.Space != space)
				{
					return false;
				}
				short sl = inventoryItemRecord.Address.Slot;
				if (sl < 0 || (space == 44 && sl >= 64) || (space == 45 && sl >= 50))
				{
					return false;
				}
				return seenSlots.Add(sl);
			}).Select((InventoryItemRecord inventoryItemRecord) =>
			{
				byte[] array10 = inventoryItemRecord.State.ToArray();
				if (array10.Length != 212)
				{
					throw new InvalidDataException("Invalid stored inventory state");
				}
				BinaryPrimitives.WriteInt16LittleEndian(array10, inventoryItemRecord.Address.Slot);
				return new InventoryListCn115.Item(array10, (space == 1) ? inventoryItemRecord.Sockets : Array.Empty<byte>(), (space == 1) ? inventoryItemRecord.Auxiliary : Array.Empty<byte>())
				{
					AvatarSuffix = ((space == 1) ? inventoryItemRecord.AvatarSuffix : 0u)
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
				IReadOnlyDictionary<uint, uint> shared = store.SharedMaterials(character.AccountId);
				array3 = SqliteAccountMaterialStore.ItemIds.Select((uint num3, int index) =>
				{
					byte[] array10 = new byte[212];
					BinaryPrimitives.WriteInt16LittleEndian(array10, checked((short)(363 + index)));
					BinaryPrimitives.WriteUInt32LittleEndian(array10.AsSpan(2), num3);
					BinaryPrimitives.WriteUInt32LittleEndian(array10.AsSpan(6), shared.GetValueOrDefault(num3));
					return new InventoryListCn115.Item(array10, Array.Empty<byte>(), Array.Empty<byte>());
				}).ToArray();
			}
			byte[] array7 = InventoryListCn115.Build(new InventoryListCn115.Body(space, (ushort)((space == 0) ? Expansion(character) : ((space == 1) ? AvatarWireExpansion(character, readOnlyList) : 0)), array3));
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

	internal async Task<bool> TryRefreshOrdinaryMoveAsync(GameConnectionState connection, CharacterRecord character, byte[] committed, CancellationToken ct)
	{
		ItemAddress itemAddress = new ItemAddress(committed[1], BinaryPrimitives.ReadInt16LittleEndian(committed.AsSpan(2)));
		ItemAddress itemAddress2 = new ItemAddress(committed[8], BinaryPrimitives.ReadInt16LittleEndian(committed.AsSpan(9)));
		ItemAddress worn;
		ItemAddress bag;
		if (itemAddress.Space != 0)
		{
			ItemAddress itemAddress3 = itemAddress2;
			ItemAddress itemAddress4 = itemAddress;
			worn = itemAddress4;
			bag = itemAddress3;
		}
		else
		{
			ItemAddress itemAddress4 = itemAddress;
			ItemAddress itemAddress3 = itemAddress2;
			worn = itemAddress3;
			bag = itemAddress4;
		}
		bool flag = bag.Space != 0 || bag.Slot < 9 || bag.Slot > options.EquipmentBagLastSlot || worn.Space != 3;
		if (!flag)
		{
			bool flag2;
			switch (worn.Slot)
			{
			case 12:
			case 13:
			case 14:
			case 15:
			case 16:
			case 17:
			case 18:
			case 19:
			case 20:
			case 21:
			case 22:
			case 23:
			case 24:
			case 25:
				flag2 = true;
				break;
			default:
				flag2 = false;
				break;
			}
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return true;
		}
		InventoryCraftState delivered = Cn115WeiyangCraftViews.Delivered(connection, character);
		if (delivered == null || connection.FullInventorySent != stamp)
		{
			return false;
		}
		InventoryCraftState fresh = store.RefreshItemsAndGold(delivered);
		Dictionary<long, InventoryItemRecord> known = delivered.Items.ToDictionary((InventoryItemRecord i) => i.Instance);
		if (fresh.Items.Count != known.Count || !fresh.Items.All(OnlyThisMove))
		{
			return false;
		}
		byte[] array = BuildBags(connection, character, fresh.Items, fresh.Gold, mainBagOnly: true)[0];
		if (!connection.Session.Owns(stamp))
		{
			return true;
		}
		connection.FullInventorySent = null;
		await connection.Sink.SendAsync(array, "CN115 equipment move main bag", ct);
		if (!connection.Session.Owns(stamp))
		{
			return true;
		}
		await RefreshAsync(connection, character, ct);
		if (connection.Session.Owns(stamp) && (object)delivered == Cn115WeiyangCraftViews.Delivered(connection, character))
		{
			Cn115WeiyangCraftViews.Remember(connection, fresh);
			connection.FullInventorySent = stamp;
		}
		return true;
		bool OnlyThisMove(InventoryItemRecord row)
		{
			if (!known.TryGetValue(row.Instance, out var value) || value.Item != row.Item)
			{
				return false;
			}
			bool flag3 = value.Address == bag || value.Address == worn;
			bool flag4 = row.Address == bag || row.Address == worn;
			if (flag3 | flag4)
			{
				return flag3 & flag4;
			}
			if (row.Address == value.Address && row.AvatarSuffix == value.AvatarSuffix && ((ReadOnlySpan<byte>)row.State.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value.State) && ((ReadOnlySpan<byte>)row.Sockets.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value.Sockets) && ((ReadOnlySpan<byte>)row.Auxiliary.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value.Auxiliary))
			{
				return ((ReadOnlySpan<byte>)row.Fusion.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)value.Fusion);
			}
			return false;
		}
	}

	internal async Task SendGroundGoldAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp))
		{
			return;
		}
		InventoryCraftState delivered = Cn115WeiyangCraftViews.Delivered(connection, character);
		if (delivered == null)
		{
			await SendBagsAsync(connection, character, ct);
			return;
		}
		InventoryCraftState fresh = store.ReadCraftState(character.AccountId, character.Id);
		byte[] array = BuildBags(connection, character, fresh.Items, fresh.Gold, mainBagOnly: true)[0];
		if (!connection.Session.Owns(stamp))
		{
			return;
		}
		await connection.Sink.SendAsync(array, "CN115 ground gold main bag", ct);
		if (connection.Session.Owns(stamp) && (object)delivered == Cn115WeiyangCraftViews.Delivered(connection, character))
		{
			InventoryItemRecord[] items = fresh.Items.Where((InventoryItemRecord i) => i.Address.Space == 0).Concat(delivered.Items.Where((InventoryItemRecord i) => i.Address.Space != 0)).ToArray();
			Cn115WeiyangCraftViews.Remember(connection, delivered with
			{
				Gold = fresh.Gold,
				Items = items
			});
		}
	}

	public async Task SendSpacesSnapshotAsync(GameConnectionState connection, CharacterRecord character, IEnumerable<byte> spaces, CancellationToken ct)
	{
		byte[] targets = spaces.Distinct().OrderBy((byte space) => space).ToArray();
		// Only project carried bags with a known wire layout. Account and special
		// spaces also depend on reconciliation performed by the full refresh.
		if (targets.Length == 0 || targets.Any(space => space is not (0 or 1 or 7)) ||
			connection.FullInventorySent != connection.Session.ReadIdentity())
		{
			await SendBagsAsync(connection, character, ct);
			return;
		}
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
		if (targets.Contains((byte)7) && Creatures != null)
		{
			await Creatures.SendListAsync(connection, character, ct);
			if (!connection.Session.Owns(stamp)) return;
		}
		InventoryCraftState craftView = store.ReadCraftState(character.AccountId, character.Id);
		byte[][] packets = BuildBags(connection, character, craftView.Items, craftView.Gold, mainBagOnly: false, onlySpaces: targets);
		foreach (byte[] packet in packets)
		{
			if (!connection.Session.Owns(stamp)) return;
			await connection.Sink.SendAsync(packet, "CN115 targeted inventory snapshot", ct);
		}
		if (!connection.Session.Owns(stamp)) return;
		if (targets.Contains((byte)1))
		{
			await SendAvatarSourcePositionsAsync(connection, character, ct);
		}
		if (connection.Session.Owns(stamp) && targets.Contains((byte)0))
			Cn115WeiyangCraftViews.Remember(connection, craftView);
	}

	public Task SendBagsAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		return SendBagsAsync(connection, character, ct, includeSymbolResonance: true);
	}

	public async Task SendBagsAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, bool includeSymbolResonance)
	{
		LogicalSession.IdentityStamp stamp = connection.Session.ReadIdentity();
		if (stamp.Account != character.AccountId || stamp.Character != character.Id || !connection.Session.Owns(stamp)) return;
		connection.FullInventorySent = null;
		ReconcileUnavailableItems(character);
		EnsureFixedExpirations(character);
		EnsureAccountCommonItems(character);
		EnsureWeiyangSlots(character);
		EnsureEmblemSlots(character);
		EnsurePetFoodSlots(character);
		EnsureRecipeSlots(character);
		EnsureCharmSlots(character);
		EnsureCreatureSlots(character);
		EnsureEquipmentOptions(character);
		if (!connection.Session.Owns(stamp)) return;
		if (Creatures != null)
		{
			await Creatures.SendListAsync(connection, character, ct);
			if (!connection.Session.Owns(stamp)) return;
		}
		InventoryCraftState craftView = store.ReadCraftState(character.AccountId, character.Id);
		byte[][] array = BuildBags(connection, character, craftView.Items, craftView.Gold);
		byte[][] array2 = array;
		foreach (byte[] array3 in array2)
		{
			if (!connection.Session.Owns(stamp)) return;
			await connection.Sink.SendAsync(array3, "CN115 owned inventory snapshot", ct);
		}
		if (!connection.Session.Owns(stamp)) return;
		await SendAvatarSourcePositionsAsync(connection, character, ct);
		if (EmblemUpgrade != null && connection.Session.Owns(stamp))
		{
			await EmblemUpgrade.SendAsync(connection, character, ct);
		}
		if (includeSymbolResonance && SymbolEmblemResonance != null && connection.Session.Owns(stamp))
		{
			await SymbolEmblemResonance.SendAsync(connection, character, ct);
		}
		if (connection.Session.ReadIdentity() == stamp)
		{
			Cn115WeiyangCraftViews.Remember(connection, craftView);
			if (stamp.Account == character.AccountId && stamp.Character == character.Id && connection.Session.Owns(stamp))
			{
				connection.FullInventorySent = stamp;
				if (WeaponSkins != null) await WeaponSkins.RestoreWeaponAsync(connection, character, ct, "bags");
			}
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
				if (fusion == null || fusion.Length == 0)
				{
					goto IL_0106;
				}
			}
			throw new InvalidDataException("Unexpected name tag slot contents");
		}
		goto IL_0106;
		IL_0106:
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
		bool flag = destination.Space == 3 && item.Item is 100354181 or 100391142;
		if (destination.Space == 47)
		{
			short slot = destination.Slot;
			flag = slot >= 200 && slot <= 208;
		}
		if (flag && item.State.Length == 212 && item.State[13] == 1)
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
				PvfWeiyangOddCatalog.Mount?[] array = value[0].EnumerateArray().Select((JsonElement v) =>
				{
					JsonElement jsonElement = v;
					if (jsonElement.ValueKind == JsonValueKind.String)
					{
						jsonElement = v;
						return PvfWeiyangOddCatalog.Mounting(jsonElement.GetString());
					}
					return (PvfWeiyangOddCatalog.Mount?)null;
				}).ToArray();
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
			if (array != null && array.Length != 0 && !array.Contains(PvfWeiyangOddCatalog.Mount.Real, null) && array.Any((PvfWeiyangOddCatalog.Mount m) =>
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
		(int, int) tuple = (array.Contains(PvfWeiyangOddCatalog.Mount.Real, null) ? (0, 99) : (100, 199));
		return ((short)tuple.Item1, (short)tuple.Item2);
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
		if (list.Count != 0 && !store.Relocate(character.AccountId, character.Id, list))
		{
			return false;
		}
		return EnsureCompassStates(character);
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
