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
	// Shared by item-use handlers that need the same atomic inventory transaction.
	// Keep the persistence object internal; callers still go through the protocol-level
	// validation before invoking UseOnce.
	internal SqliteInventoryStore PersistenceStore => store;

    private ICharacterStore? expertJobCharacters;

    /// <summary>Bound by the authenticated selection handler without changing host constructor ABI.</summary>
    public void BindExpertJobs(ICharacterStore characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        ICharacterStore? previous = Interlocked.CompareExchange(ref expertJobCharacters, characters, null);
        if (previous != null && !ReferenceEquals(previous, characters))
            throw new InvalidOperationException("Inventory expert-job source already bound to another character store");
    }

	public sealed record GroundPickup(Cn115StackGrantPlanner.Plan Plan, short Slot);

	private readonly ConcurrentDictionary<uint, PvfEquipmentRules.Rule> _rules = new ConcurrentDictionary<uint, PvfEquipmentRules.Rule>();

	private readonly ConcurrentDictionary<uint, bool> _clones = new ConcurrentDictionary<uint, bool>();

	private readonly ConcurrentDictionary<uint, uint> _fame = new ConcurrentDictionary<uint, uint>();

	public Cn115Skills? Skills { get; set; }

	public Cn115GuildStore? Guilds { get; set; }

    public Cn115GuildTraining? GuildTraining { get; internal set; }

	public Cn115ArtifactAvatars? ArtifactAvatars { get; set; }

	public Cn115Disguises? Disguises { get; set; }

	public Cn115RosterUnlocks? RosterUnlocks { get; set; }

	public Cn115BlackDiamond? BlackDiamond { get; set; }

	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; set; }

	public Func<CharacterRecord, uint>? ExplorerLevel { get; set; }
    public Cn115BoxProjection? CollectionBoxes { get; set; }

	public PvfMagicSealCatalog? MagicSeals { get; set; }

	public Cn115EquipmentArmory Armory { get; } = new Cn115EquipmentArmory(store, options);

	public Cn115OptionCollection? OptionCollection { get; set; }

	public PvfOptionSystemsCatalog? OptionSystems { get; set; }

	public PvfSoleEquipmentCatalog? SoleEquipment { get; set; }

	public Cn115KnightShields? KnightShields { get; set; }

	public Cn115NpcFavor? NpcFavor { get; set; }

	public Cn115CubeContract? CubeContract { get; set; }

	public Cn115Creatures? Creatures { get; set; }

	public Cn115TitleAppearanceStore? TitleAppearances { get; set; }

	public Cn115TitleUseRuntime? TitleUse { get; set; }

	public Cn115OathSelection? OathSelection { get; set; }

	public Cn115BuffSwap? BuffSwap { get; set; }

	public Cn115EmblemUpgrade? EmblemUpgrade { get; set; }

	public bool AccountCommonItemsEnabled { get; set; }

	public bool ItemsNeverExpire => options.LocalPermanentItems;

    internal bool CanUseBagStack(CharacterRecord owner, InventoryItemRecord item, PvfContentRecord definition, DateTime? expires)
    {
        var rule = PvfStackableInventoryRules.Read(definition);
        return item.Item == rule.Item && item.Address.Space == 0 && Cn115StackableSlots.Space(rule) == 0
            && Cn115StackableSlots.CanPlace(rule, item.Address.Slot, options)
            && !Cn115ItemExpiration.IsExpired(item.State, expires, ExpirationNow(owner), ItemsNeverExpire);
    }

	public Cn115LocalActivityCalendar? LocalCalendar { get; init; }

    // The provider returns null outside the one short-lived isolated QA lease.
    public Func<long,long,DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
    private DateTimeOffset ExpirationNow(CharacterRecord owner) =>
        IsolatedFixtureUtc?.Invoke(owner.AccountId,owner.Id) ?? (time ?? TimeProvider.System).GetUtcNow();

	internal static bool DailyIllusionItem(uint id) => id is >=490003568 and <=490003572 or 490003665;

	// Only the five ordinary puzzle materials and their daily bag expire at 06:00.
	// The separate selection box and the guardian stone have no daily-delete tag.
	internal static void CheckIllusionDay(PvfContentRecord script)
	{
		var rule=PvfStackableInventoryRules.Read(script);
		var flag=PvfUpgradeTicket.Values(script,"[daily delete item]");
		if(!DailyIllusionItem(rule.Item) || rule.ExpirationLocal.HasValue || rule.MonthlyDeletion
			|| rule.Type!=(rule.Item==490003665?"[booster]":"[material]") || flag.Length!=1
			|| flag[0].ValueKind!=JsonValueKind.Number || !flag[0].TryGetInt32(out int day) || day!=1)
			throw new InvalidDataException("Invalid illusion daily material definition");
	}

	internal DateTime? DeadlineOnDelivery(PvfStackableInventoryRules.Rule rule, PvfContentRecord script) =>
        DeadlineAt(rule, script, (time ?? TimeProvider.System).GetUtcNow());

    private DateTime? DeadlineAt(PvfStackableInventoryRules.Rule rule, PvfContentRecord script, DateTimeOffset deliveredAt)
	{
		if (LocalCalendar == null || rule.ExpirationLocal.HasValue || ItemsNeverExpire)
			return rule.ExpirationLocal;
		if (DailyIllusionItem(rule.Item))
		{
			CheckIllusionDay(script);
			return Cn115LocalActivityCalendar.NextDailyReset(deliveredAt).DateTime;
		}
		if (Cn115LocalActivityCalendar.IsCommissionLetter(rule.Item))
		{
			var daily = PvfUpgradeTicket.Values(script, "[daily delete item]");
			if (rule.Type != "[quest receive]" || daily.Length != 1 || daily[0].ValueKind != JsonValueKind.Number
				|| !daily[0].TryGetInt32(out int enabled) || enabled != 1 || rule.MonthlyDeletion)
				throw new InvalidDataException("Commission letter lacks its daily expiry");
			return Cn115LocalActivityCalendar.NextDailyReset(deliveredAt).DateTime;
		}
        var absolute = LocalCalendar.AbsoluteSourceDeadline(script, deliveredAt);
        if (absolute.HasValue) return absolute.Value.ToOffset(Cn115LocalActivityCalendar.Zone).DateTime;
        int? portableDays = LocalCalendar.RelativeUseDays(script);
        if (portableDays.HasValue)
            return deliveredAt.ToOffset(Cn115LocalActivityCalendar.Zone).DateTime.AddDays(portableDays.Value);
		int? days = LocalCalendar.SkinSourceDays(rule.Item);
		var current = deliveredAt;
		if (days == null) return LocalCalendar.InventoryReset(script, current);
		DateTime local = current.ToOffset(Cn115LocalActivityCalendar.Zone).DateTime;
		var period = PvfUpgradeTicket.Values(script, "[usable period]");
		if (rule.MonthlyDeletion || period.Length != 1 || !period[0].TryGetInt32(out int value) || value != days)
			throw new InvalidDataException("Skin ticket period contradicts the pinned source");
		return local.AddDays(value);
	}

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
		foreach (IGrouping<byte, InventoryItemRecord> item in from i in Items(character).Where(delegate(InventoryItemRecord i)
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

    public PvfEquipmentPointCatalog OathPoints { get; init; }

	public uint Fame(CharacterRecord character) => Fame(character, CollectionBoxes?.Read(character));

    public (uint Fame,byte[] Combat) CharacterStats(CharacterRecord character)
    {
        var bonus=CollectionBoxes?.Read(character);
        var combined=new Dictionary<string,long>(StringComparer.Ordinal);
        if(bonus!=null)foreach(var pair in bonus)combined[pair.Key]=pair.Value;
        if(GuildTraining is {} training)foreach(var pair in training.ReadBonus(character))
            combined[pair.Key]=checked(combined.GetValueOrDefault(pair.Key)+pair.Value);
        var projectedFame=Fame(character,bonus,combined);
        return (projectedFame,Cn115BoxProjection.Combat(character,Convert.FromHexString(options.TownCombatHex),combined));
    }

    private uint Fame(CharacterRecord character,IReadOnlyDictionary<string,long>? bonus,Dictionary<string,long>? combat=null)
    {
        ulong num = checked((ulong)(bonus?.GetValueOrDefault("fame value") ?? 0));
        var fameBlessing=store.ReadFameBlessing(character.AccountId,character.Id);
        if(fameBlessing?.Active((time ?? TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds())==true) num+=fameBlessing.Amount;
        var wornOath=OathPoints!=null && fameCatalog!=null ? new List<InventoryItemRecord>(12) : null;
		ulong num2 = 0uL;
		PvfEquipmentRules.Rule rule2 = default(PvfEquipmentRules.Rule);
		foreach (InventoryItemRecord item in Items(character).Where(delegate(InventoryItemRecord i)
		{
            if (TimedAccessoryExpired(i, (time ?? TimeProvider.System).GetUtcNow())) return false;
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
            if(wornOath!=null && item.Address.Space==3 && item.Address.Slot is >=38 and <=49 &&
                Rule(item.Item) is {} worn && worn.Type==(item.Address.Slot==49?"[oath]":"[primer]") &&
                Cn115EquipmentSlots.PrimerFits(item.Address.Slot,worn.Type,PvfNpcShopCatalog.Scalar(source,"[rarity]")) && character.Level>=worn.MinimumLevel)
                wornOath.Add(item);
			ulong num3 = _fame.GetOrAdd(item.Item, (uint _) => PvfFameCatalog.BaseValue(source, fameCatalog));
			int? energyLevel=null;
            // [SERVER_POLICY V5-EV-ENERGY] Only held, equipped qualifying items can
            // contribute. Never modify global PVF requirements or the base fame cache.
            if(item.Address.Space==3 && Rule(item.Item)?.MinimumLevel==70 &&
               Cn115EnergyLevel.Read(content,item.Item) is {} energy &&
               Cn115EquipmentSlots.Type(character,item.Address.Slot,energy.Part)==energy.Part)
            {
                int actual=store.EnergyLevel(character.AccountId,character.Id,item.Instance,item.Item);
                if(actual>70)
                {
                    energyLevel=actual;
                    if(combat!=null)Cn115EnergyLevel.AddStats(combat,energy,actual);
                }
            }
            num3 += UpgradeFame(item, source,energyLevel);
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
        if(wornOath is {Count:>0})num+=fameCatalog!.OathFame(OathPoints!.EquippedOath(wornOath));
		return (uint)Math.Min(num + num2, 4294967295uL);
	}

	private uint UpgradeFame(InventoryItemRecord item, PvfContentRecord source,int? energyLevel)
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
		int minimumLevel = energyLevel ?? rule.MinimumLevel;
		string type = rule.Type;
		byte reinforcement = state.Reinforcement;
		byte amplifyType = state.AmplifyType;
		uint val = PvfFameCatalog.UpgradeValue(upgradeFame, minimumLevel, type, reinforcement, amplifyType >= 1 && amplifyType <= 4);
		uint val2 = ((!source.Sections.TryGetProperty("[fame value exclusion]", out var _) && PvfForgingCatalog.AllowsWeapon(source)) ? (fameCatalog?.ForgingValue(options.UpgradeFame, minimumLevel, rule.Type, EquipmentForgingCn115.Read(item.State)) ?? 0) : 0u);
		return Math.Max(val, val2);
	}

	public bool IsClone(uint id)
	{
		return _clones.GetOrAdd(id, delegate(uint item)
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
		PvfEquipmentRules.Rule rule = (((object)pvfContentRecord == null) ? null : PvfEquipmentRules.Read(pvfContentRecord) ?? Cn115ChronicleSources.Read(content,pvfContentRecord)?.Source);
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

    // [SERVER_POLICY] Only the confirmed CN event wrist and three rental accessories.
    // A saved nonzero deadline is never renewed by a move, reselect or legacy migration.
    private static bool TimedAccessory(uint item) => item == 100312071 || Cn115EventJewelry.IsRental(item);

    private bool StampTimedAccessory(uint item, byte[] state, DateTimeOffset? at = null)
    {
        if (!TimedAccessory(item) || ItemsNeverExpire || LocalCalendar == null) return false;
        var (path, type) = item switch
        {
            100312071 => ("wrist/100312071.equ", "[wrist]"),
            400310137 => ("wrist/chn_400310137.equ", "[wrist]"),
            400300136 => ("amulet/chn_400300136.equ", "[amulet]"),
            400320141 => ("ring/chn_400320141.equ", "[ring]"),
            _ => throw new InvalidDataException("Unrecognized timed accessory")
        };
        var equip = content.FindEquipment(item);
        if (equip == null || equip.Path != "equipment/character/common/" + path || Rule(item)?.Type != type)
            throw new InvalidDataException("Timed accessory does not match the pinned equipment table");
        if (Cn115EventJewelry.IsRental(item))
        {
            var minimum = PvfUpgradeTicket.Values(equip, "[minimum level]");
            if (minimum.Length != 1 || !minimum[0].TryGetInt32(out int level) || level != 70)
                throw new InvalidDataException("Changed rental jewelry level");
        }
        var term = PvfUpgradeTicket.Values(equip, "[usable period]");
        if (term.Length != 1 || !term[0].TryGetInt32(out int days) || days != 30)
            throw new InvalidDataException("Unverified timed accessory period");
        return Cn115ItemExpiration.FillMissing(state,
            (at ?? (time ?? TimeProvider.System).GetUtcNow()).ToOffset(Cn115LocalActivityCalendar.Zone).DateTime.AddDays(days));
    }

    private bool TimedAccessoryExpired(InventoryItemRecord row, DateTimeOffset now) =>
        TimedAccessory(row.Item) && LocalCalendar != null && row.State.Length == 212 &&
        Cn115ItemExpiration.IsExpired(row.State, null, now, ItemsNeverExpire);

	public void EnsureFixedExpirations(CharacterRecord character)
	{
		if (stackables == null)
		{
			return;
		}
		var migrationTime = ExpirationNow(character);
        var repairs = new List<(InventoryItemRecord Row, byte[] Replacement)>();
		foreach (InventoryItemRecord item in AccountCommonItemsEnabled ? MaterialItems(character) : Items(character))
		{
			byte space = item.Address.Space;
            // Give an unstamped legacy instance its first term on migration. Preserve all other bytes.
            if (TimedAccessory(item.Item) && space is 0 or 2 or 3 && item.State.Length == 212 &&
                BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == item.Item)
            {
                byte[] accessory = item.State.ToArray();
                if (StampTimedAccessory(item.Item, accessory, migrationTime)) repairs.Add((item, accessory));
                continue;
            }
			bool flag = ((space == 0 || space == 2 || space == 7 || (uint)(space - 44) <= 1u) ? true : false);
			if (!flag || item.State.Length != 212)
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
                uint saved = BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(Cn115ItemExpiration.Offset));
                var authored = LocalCalendar?.AbsoluteUseCutoff(pvfContentRecord);
                bool migrateAuthored = authored.HasValue && authored.Value < Cn115LocalActivityCalendar.Anchor
                    && saved == authored.Value.ToUnixTimeSeconds();
                if (!ItemsNeverExpire && saved != 0 && !migrateAuthored) continue;
				if (!SqliteAccountCommonItemStore.IsAccountSpace(item.Address.Space) || Cn115MaterialInventory.CanConsume(item, rule))
				{
					// Legacy unstamped inventory is dated once, not extended on subsequent loads.
                    // [SERVER_POLICY] The two scoped portable lifetimes start once
                    // on migration. Existing nonzero deadlines remain unchanged.
                    DateTime? localExpiration = authored.HasValue || LocalCalendar?.RelativeUseDays(pvfContentRecord) != null
                        || (LocalCalendar != null && (DailyIllusionItem(rule.Item)
                            || pvfContentRecord.Sections.TryGetProperty("[daily delete item]", out _)
                            || pvfContentRecord.Sections.TryGetProperty("[monthly delete]", out _)
                            || pvfContentRecord.Sections.TryGetProperty("[fatiguetime monthly delete]", out _)))
                        ? DeadlineAt(rule, pvfContentRecord, migrationTime)
                        : rule.ExpirationLocal ?? (rule.MonthlyDeletion
                            ? Cn115ItemExpiration.NextMonthlyDeletion(migrationTime.ToOffset(Cn115LocalActivityCalendar.Zone).DateTime)
                            : (DateTime?)null);
                    if (migrateAuthored && !ItemsNeverExpire) Cn115ItemExpiration.Clear(array);
					if (ItemsNeverExpire ? Cn115ItemExpiration.Clear(array) : Cn115ItemExpiration.FillMissing(array, localExpiration))
					{
						if (!item.State.AsSpan().SequenceEqual(array)) repairs.Add((item, array));
					}
				}
			}
			catch (InvalidDataException)
			{
			}
		}
		if (repairs.Count != 0 && !store.RepairItemExpirations(character.AccountId, character.Id,
            repairs, migrationTime))
            throw new InvalidOperationException("Inventory changed during expiration repair; retry the snapshot");
    }

	public void PruneExpiredItems(CharacterRecord character)
	{
		if (ItemsNeverExpire || stackables == null || LocalCalendar == null) return;
		DateTimeOffset now = ExpirationNow(character);
		var expired = new List<InventoryItemRecord>();
		foreach (var item in AccountCommonItemsEnabled ? store.ListWithAccountCommonItems(character.AccountId, character.Id) : store.List(character.AccountId, character.Id))
		{
			if (item.Address.Space is not (0 or 2 or 7 or 44 or 45)) continue;
            // Keep worn and augmented rows recoverable; only plain unequipped instances enter the archive.
            if (TimedAccessory(item.Item))
            {
                if (item.Address.Space is 0 or 2 && TimedAccessoryExpired(item, now) &&
                    BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) == item.Item && item.AvatarSuffix == 0 &&
                    item.Sockets.Length == 0 && item.Auxiliary.Length == 0 && item.Fusion is not { Length: > 0 })
                    expired.Add(item);
                continue;
            }
			var source = stackables.FindStackable(item.Item);
			if (source == null) continue;
			try
			{
				if (Cn115ItemLifetimes.ShouldRemove(item, source, LocalCalendar, now)) expired.Add(item);
			}
			catch (InvalidDataException)
			{
				// Unknown scripts retain their inventory rows for review.
			}
		}
		if (expired.Count != 0 && !store.ArchiveExpiredItems(character.AccountId, character.Id, expired, now))
			throw new InvalidOperationException("Inventory changed during expiration cleanup, retry the snapshot");
	}

	public bool ApplyOrdinaryReward(CharacterRecord character, string key, uint experience, byte level, uint gold, InventoryGrant? item = null, AdventureCheckpoint? adventure = null, QuestMaterialPlan? materials = null, Action<string>? rejected = null, IReadOnlyList<ActivityStateGrant>? activityProgress = null, long activityNowUnix = 0, byte? slainKind = null)
	{
		return store.ApplyDungeonReward(character.AccountId, character.Id, key, character.Experience, experience, level, gold, item, materials?.Grant.NewItems, materials?.Grant.Updates, adventure, materials?.Inventory, materials?.Quests, rejected: rejected, activityProgress: activityProgress, activityNowUnix: activityNowUnix,
            weaponGrowth: slainKind is byte kind ? itemId => Cn115DragonLeap.Credit(content,itemId,kind) : null);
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
			Cn115StackGrantPlanner.Plan plan = new Cn115ShopInventory(stackables ?? content, this, options).Plan(Items(character), new global::_003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num, 1u)), null, new global::_003C_003Ez__ReadOnlySingleElementList<MailAttachment>(new MailAttachment(num, 1u, core, Array.Empty<byte>(), Array.Empty<byte>())));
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
			Cn115StackGrantPlanner.Plan plan2 = new Cn115ShopInventory(stackables, this, options).Plan(Items(character), new global::_003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num, 1u)), null, new global::_003C_003Ez__ReadOnlySingleElementList<MailAttachment>(new MailAttachment(num, 1u, core, Array.Empty<byte>(), Array.Empty<byte>())));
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
		Cn115StackGrantPlanner.Plan plan3 = new Cn115ShopInventory(stackables, this, options).Plan(Items(character), new global::_003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((num, num2)), null, new global::_003C_003Ez__ReadOnlySingleElementList<MailAttachment>(new MailAttachment(num, num2, core, Array.Empty<byte>(), Array.Empty<byte>())), null, allowQuestItems: true);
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
		InventoryGrant[] array = (from item in new (short Slot, uint Item)[6]
			{
				(12, 101030782u),
				(14, 400080184u),
				(15, 400180181u),
				(16, 400130181u),
				(17, 400280186u),
				(18, 400230179u)
			}
			where CanWearAtStart(character, item.Item, item.Slot)
			select new InventoryGrant(item.Item, new ItemAddress(3, item.Slot), NewItemState(item.Item, 999999995u))).ToArray();
		if (array.Length == 0)
		{
			return true;
		}
		return store.GrantOnce(character.AccountId, character.Id, "slayer-starting-equipment-v1", array, 0, 9, checked((short)options.EquipmentBagLastSlot));
	}

	/// <summary>
	/// 序章引导奖励：按主 PVF <c>[escalade tutorial reward]</c> 发放（依据：本机 PVF 表 + 本机客户端 C143 reward=1）。
	/// 每件道具写 212B 堆叠状态：<c>[0..2]=slot i16</c>、<c>[2..6]=item u32</c>、<c>[6..10]=count u32</c>；落库后整包回推背包。
	/// </summary>
	public async Task<IReadOnlyList<(short Slot, uint Item, uint Count)>> GrantTutorialRewardsAsync(GameConnectionState connection, CharacterRecord character, byte flag, IReadOnlyList<(uint Item, uint Count)> rewards, CancellationToken ct)
	{
		List<(short, uint, uint)> list = new List<(short, uint, uint)>();
		if (rewards.Count == 0)
		{
			return list;
		}
		HashSet<short> hashSet = new HashSet<short>();
		foreach (InventoryItemRecord item in Items(character))
		{
			if (item.Address.Space == 0)
			{
				hashSet.Add(item.Address.Slot);
			}
		}
		foreach ((uint Item, uint Count) reward in rewards)
		{
			uint num2 = reward.Item;
			uint num3 = reward.Count;
			if (num3 == 0 || num2 <= 2 || Stackable(num2) is not { } definition)
			{
				continue;
			}
			string text = $"tutorial-flag-{flag}-{num2}";
			if (store.HasGrant(character.AccountId, character.Id, text))
			{
				continue;
			}
			short num4 = -1;
			var rule = PvfStackableInventoryRules.Read(definition);
			if (Cn115StackableSlots.Space(rule) != 0) continue;
			var (first, last) = Cn115StackableSlots.Range(rule, options);
			// Only the tutorial consumable partition may use quick slots. Never displace a player slot.
            if (first == options.ShopConsumableFirstSlot && Cn115StackableSlots.AllowsQuickSlot(rule))
            {
                for (short slot = Cn115StackableSlots.QuickFirst; slot <= Cn115StackableSlots.QuickLast; slot++)
                {
                    if (hashSet.Contains(slot)) continue;
                    num4 = slot;
                    break;
                }
            }
            for (short num5 = first; num4 < 0 && num5 <= last; num5++)
			{
				if (!hashSet.Contains(num5))
				{
					num4 = num5;
					break;
				}
			}
			if (num4 < 0)
			{
				break;
			}
			byte[] array = new byte[212];
			BinaryPrimitives.WriteInt16LittleEndian(array, num4);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), num2);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num3);
			if (store.Grant(character.AccountId, character.Id, text, num2, new ItemAddress(0, num4), array, Array.Empty<byte>(), Array.Empty<byte>()))
			{
				hashSet.Add(num4);
				list.Add((num4, num2, num3));
			}
		}
		if (list.Count > 0)
		{
			await SendBagsAsync(connection, character, ct, () => connection.Session.SelectedCharacterId == character.Id, includeAncillary: false);
		}
		return list;
	}

	private bool CanWearAtStart(CharacterRecord character, uint item, short slot)
	{
		PvfEquipmentRules.Rule rule = Rule(item);
		if ((object)rule != null)
		{
			string text = Cn115EquipmentSlots.Type(character, slot, rule.Type);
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
		object obj = Skills?.Catalog.For(character.Job).JobToken;
		if (obj == null)
		{
			if (character.Job != 0)
			{
				return null;
			}
			obj = "[swordman]";
		}
		return (string?)obj;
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
        StampTimedAccessory(id, array2);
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
        if (address.Space == 3 && TimedAccessoryExpired(item, (time ?? TimeProvider.System).GetUtcNow())) return false;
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
			// [SERVER_POLICY] Pending otherworldly energy may be moved in the bag, not equipped.
			if (shape == TownEquipmentCn115.Shape.Ordinary && item.State.Length == 212
				&& EquipmentEnhancementCn115.Read(item.State).AmplifyType == 0x80)
				return false;
			string text = Cn115EquipmentSlots.Type(character, address.Slot, rule.Type);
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

	internal int ApplyAvatarPreset(CharacterRecord character, int preset, IReadOnlyList<AvatarPresetEntry> plan,
		string operationKey, Action? ensureSelected)
	{
		SqliteInventoryStore.AvatarPartMove? Prepare(InventoryItemRecord source, InventoryItemRecord? worn, ItemAddress target)
		{
			if (source.State.Length != 212 || Shape(source.Item) != TownEquipmentCn115.Shape.Avatar ||
				Rule(source.Item) is not { } rule || Cn115EquipmentSlots.Type(character, target.Slot, rule.Type) != rule.Type ||
				!CanPlace(character, source, target)) return null;
			bool link = worn != null && IsClone(worn.Item) && !IsClone(source.Item);
			if (link && Rule(worn!.Item)?.Type != rule.Type) return null;
			var request = new ItemMoveCn115.Request(1, source.Address.Slot, source.Item, 1,
				Cn115EquipmentSlots.EquippedSpace, target.Slot, worn?.Item ?? 0, 0);
			var key = $"{operationKey}:part={target.Slot}:instance={source.Instance}";
			if (key.Length > 128) return null;
			return new(link, key, ItemMoveCn115.BuildRequest(request),
				ItemMoveCn115.BuildSuccess(request, Convert.FromHexString(options.EquipmentMoveTrailerHex)));
		}
		return store.ApplyAvatarPreset(character.AccountId, character.Id, preset,
			plan.Select(e => (e.Part, e.Instance)).ToArray(), Prepare,
			(item, destination) => CanPlaceMovedItem(character, item, destination),
			InheritAvatarAppearance, UnsealWornOdd, ensureSelected);
	}

	public bool Move(CharacterRecord character, ItemMoveCn115.Request move, string? operationKey = null)
		=> Move(character, move, operationKey, null);

	public bool Move(CharacterRecord character, ItemMoveCn115.Request move, string? operationKey, Action? ensureHatchSelection)
	{
		ensureHatchSelection?.Invoke();
		if (operationKey != null && (object)store.FindUse(character.AccountId, character.Id, operationKey, ItemMoveCn115.BuildRequest(move)) != null)
		{
			return true;
		}
		IReadOnlyList<InventoryItemRecord> readOnlyList = Items(character);
		ItemAddress left = new ItemAddress(move.Bag, move.Slot);
		ItemAddress right = new ItemAddress(move.OtherBag, move.OtherSlot);
		InventoryItemRecord inventoryItemRecord = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == left);
		InventoryItemRecord inventoryItemRecord2 = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == right);
		// [SERVER_POLICY] Only empty destinations on the five normal 56-slot pages are
		// capacity gated. Never strand an existing item; quick, pet and avatar slots are separate.
		bool LockedEmpty(ItemAddress address, InventoryItemRecord occupant)
		{
			return occupant == null && Cn115StackableMovement.IsLockedPageSlot(store, character, address);
		}
		if (LockedEmpty(right, inventoryItemRecord2) || LockedEmpty(left, inventoryItemRecord)) return false;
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
		return Creatures?.TryHatchOnEquip(character, move, readOnlyList, operationKey, ensureHatchSelection) ?? store.Swap(character.AccountId, character.Id, new ItemAddress(move.Bag, move.Slot), move.Item, new ItemAddress(move.OtherBag, move.OtherSlot), move.OtherItem, (InventoryItemRecord item, ItemAddress address) => (move.Count == 0 || item.Address != left || WholeSource(item)) && CanPlaceMovedItem(character, item, address), operationKey, (operationKey == null) ? null : ItemMoveCn115.BuildRequest(move), (operationKey == null) ? null : ItemMoveCn115.BuildSuccess(move, Convert.FromHexString(options.EquipmentMoveTrailerHex)), InheritAvatarAppearance, UnsealWornOdd, ensureCurrentSelection: ensureHatchSelection, discardExpiredItem: IsExpiredNameTag);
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
		return items.Where((InventoryItemRecord i) => i.Address.Space == 3 && i.Address.Slot != Cn115EquipmentSlots.NameTag).Select(delegate(InventoryItemRecord item)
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
		bool dualWeapon = Cn115EquipmentSlots.SupportsDualWeapons(character);
		return items.Where(delegate(InventoryItemRecord i)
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
				flag = (flag2 || (shield && i.Address.Slot == 24) || (dualWeapon && i.Address.Slot == Cn115EquipmentSlots.VagabondOffhandWeapon)) && i.Address.Slot != Cn115EquipmentSlots.NameTag;
			}
			return flag;
		}).Select(delegate(InventoryItemRecord item)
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
		=> EntityTail(character, null);

	private byte[] EntityTail(CharacterRecord character, GuildDisplayEntityCn115.Entry? guildDisplay)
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
		tail = Disguises?.Project(character, tail) ?? tail;
		tail = Cn115TitleAppearanceProjection.Project(TitleAppearances, character.AccountId, character.Id, tail);
        ICharacterStore characters = expertJobCharacters
            ?? throw new InvalidOperationException("Expert-job profile requires the authenticated character store");
        CharacterExpertJobRecord? expert = characters.FindExpertJob(character.AccountId, character.Id);
        tail = Cn115ExpertJobProfileWire.Project(tail, expert?.Job ?? 0, expert?.Experience ?? 0);
        if (guildDisplay is not null) return GuildDisplayEntityCn115.Apply(tail, guildDisplay);
        return Guilds is null ? tail : GuildDisplayEntityCn115.Apply(tail,
            Cn115GuildMemberSnapshotWire.Display(Guilds.ReadMemberSnapshot(character.Id)));
	}

	public byte[] EntityState(CharacterRecord character)
	{
		byte[] array = FameStateCn115.Entity(Convert.FromHexString(options.TownEntityStateHex), Fame(character));
		array = RosterUnlocks?.ProjectEntity(character.AccountId, character.Id, array) ?? array;
		return ArtifactAvatars?.Project(character, array) ?? array;
	}

	public byte[] BuildAppearance(GameConnectionState connection, CharacterRecord character)
		=> BuildAppearance(connection, character, null);

	public byte[] BuildAppearance(GameConnectionState connection, CharacterRecord character,
        GuildDisplayEntityCn115.Entry? guildDisplay)
	{
		byte[] array = TownSlayerEntityCn115.Build(new TownSlayerEntityCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, EntityState(character), checked((ushort)character.Id), character.NameBytes, new byte[5]
		{
			character.Job,
			AwakeningCn115.PackGrowth(character.Growth, character.Awakening),
			character.Level,
			0,
			0
		}, Appearance(character), EntityTail(character, guildDisplay)));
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
        => BuildStats(connection, character, null) ?? throw new InvalidOperationException("Character context changed while building stats");

    public byte[]? BuildStats(GameConnectionState connection, CharacterRecord character, Func<bool>? isCurrent)
    {
        bool Current() => isCurrent?.Invoke() != false;
        if (!Current()) return null;
		byte[] cn115KeyMaterial = connection.Cn115KeyMaterial;
		byte[] array = Convert.FromHexString(options.TownStatsFooterHex);
		uint? explorerLevelSent = ExplorerLevel?.Invoke(character);
		if (explorerLevelSent.HasValue)
		{
			uint valueOrDefault = explorerLevelSent.GetValueOrDefault();
			array = ExplorerEffectCn115.Footer(array, valueOrDefault);
		}
		var (fame,combat) = CharacterStats(character);
		byte[] skills = Convert.FromHexString(options.TownSkillsHex);
		if (skills.Length % 3 != 0)
		{
			throw new InvalidDataException("Invalid configured skill rows");
		}
		byte[][] skills2 = (from i in Enumerable.Range(0, skills.Length / 3)
			select skills.AsSpan(i * 3, 3).ToArray()).ToArray();
		byte[] array2 = TownSlayerStatsCn115.Build(checked(new TownSlayerStatsCn115.Body(connection.Cn115ServerNo, connection.Cn115ChannelNo, EquipmentSlotLocksCn115.Stats(FameStateCn115.Stats(Convert.FromHexString(options.TownStatsStateHex), fame), character.EquipmentSlots), (ushort)character.Id, (ulong)character.Experience, combat, EquipmentSlotLocksCn115.ExtraEquipment(character.EquipmentSlots), Worn(character), NameTagStats(character), new byte[8], byte.MaxValue, Skills?.Stats(character) ?? new TownSlayerStatsCn115.SkillPage[2]
		{
			new TownSlayerStatsCn115.SkillPage(skills2, new byte[53]),
			new TownSlayerStatsCn115.SkillPage(skills2, new byte[53])
		}, Creatures?.WornLevel(character) ?? 0, Array.Empty<byte[]>(), array)), Shape);
        if (!Current()) return null;
		connection.ExplorerLevelSent = explorerLevelSent;
        if (!Current()) return null;
		return Cn115PacketCipher.BuildOp2(cn115KeyMaterial, array2, compressed: true);
	}

	public Task RefreshAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
		=> RefreshAsync(connection, character, ct, static () => true);

	public Task RefreshAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<bool> canSend)
		=> RefreshAsync(connection, character, ct, canSend, includeAncillary: true);

	public async Task RefreshAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<bool> canSend, bool includeAncillary)
	{
		ArgumentNullException.ThrowIfNull(canSend);
		bool Current() => !ct.IsCancellationRequested && canSend();
		if (!Current()) return;
        async Task<bool> SendCurrent(byte[] packet, string label)
        {
            if (!Current()) return false;
            if (connection.Sink is IGuardedPacketSink guarded)
                return await guarded.SendGuardedAsync(packet, label, Current, ct).ConfigureAwait(false);
            if (!Current()) return false;
            await connection.Sink.SendAsync(packet, label, ct).ConfigureAwait(false);
            return true;
        }
		byte[][] frames = BuildRefresh(connection, character);
		if (!Current()) return;
		if (!await SendCurrent(frames[0], "CN115 saved equipment appearance").ConfigureAwait(false)) return;
		if (!Current()) return;
		if (!await SendCurrent(frames[1], "CN115 saved equipment stats").ConfigureAwait(false)) return;
		if (!Current()) return;
		if (frames.Length == 3)
		{
			if (!await SendCurrent(frames[2], "CN115 restore scene state after equipment refresh").ConfigureAwait(false)) return;
			if (!Current()) return;
		}
        if (!includeAncillary) return;
		if (Creatures != null)
		{
			await Creatures.SendGrowthAsync(connection, character, ct);
			if (!Current()) return;
		}
		if (OathSelection != null)
		{
			await OathSelection.SendAsync(connection, character, ct);
			if (!Current()) return;
		}
		if (BuffSwap != null)
		{
			await BuffSwap.SendAsync(connection, character, force: false, ct);
		}
	}

	public byte[][] BuildBags(GameConnectionState connection, CharacterRecord character, IReadOnlyList<InventoryItemRecord>? owned = null, uint? gold = null)
		{
        connection.SacredBlessingTransition = (previous,next) =>
        {
            if(!store.TransitionSacredBlessing(character.AccountId,character.Id,previous?.RunId,next?.RunId,(time??TimeProvider.System).GetUtcNow().ToUnixTimeMilliseconds()))
                throw new InvalidDataException("Sacred blessing run transition conflict");
        };
        return BuildBagsCore(connection, character, owned, gold, readOnly: false);
    }

	internal byte[][] BuildBagsReadOnly(GameConnectionState connection, CharacterRecord character)
		=> BuildBagsCore(connection, character, null, null, readOnly: true);

	private byte[][] BuildBagsCore(GameConnectionState connection, CharacterRecord character, IReadOnlyList<InventoryItemRecord>? owned, uint? gold, bool readOnly)
	{
		IReadOnlyDictionary<uint, uint> shared = readOnly ? store.PreviewSharedMaterials(character.AccountId) : store.SharedMaterials(character.AccountId);
		IReadOnlyList<InventoryItemRecord> readOnlyList = owned ?? Items(character);
		if (readOnly)
		{
			// Exclude staging already represented in the logical shared/common projection.
			readOnlyList = readOnlyList.Where(i => (!AccountCommonItemsEnabled || !SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space))
				&& (!(i.Address.Space is 0 or 36) || !SqliteAccountMaterialStore.Contains(i.Item))).ToArray();
		}
		// Project may ensure creature state; rejected requests must not do that.
		if (!readOnly && Creatures != null)
		{
			readOnlyList = Creatures.Project(character, readOnlyList);
		}
		if (AccountCommonItemsEnabled)
		{
			IReadOnlyList<InventoryItemRecord> readOnlyList2 = readOnlyList;
			IReadOnlyList<InventoryItemRecord> readOnlyList3 = readOnly ? store.PreviewAccountCommonItems(character.AccountId) : store.AccountCommonItems(character.AccountId);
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
			readOnlyList = new global::_003C_003Ez__ReadOnlyArray<InventoryItemRecord>(array);
		}
		List<byte[]> list = new List<byte[]>();
		byte[] array2 = ((!AccountCommonItemsEnabled) ? new byte[6] { 0, 1, 7, 36, 47, 48 } : new byte[8] { 0, 1, 7, 36, 44, 45, 47, 48 });
		foreach (byte space in array2)
		{
			InventoryListCn115.Item[] array3 = readOnlyList.Where((InventoryItemRecord i) => i.Address.Space == space).Select(delegate(InventoryItemRecord i)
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
				array3 = SqliteAccountMaterialStore.ItemIds.Select(delegate(uint num3, int index)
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

	internal async Task SendBagsReadOnlyAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<bool> canSend)
	{
		if (!canSend() || ct.IsCancellationRequested) return;
		byte[][] frames = BuildBagsReadOnly(connection, character);
		foreach (byte[] frame in frames)
		{
			if (!canSend() || ct.IsCancellationRequested) return;
			if (connection.Sink is IGuardedPacketSink guarded)
			{
				if (!await guarded.SendGuardedAsync(frame, "CN115 read-only owned inventory snapshot", canSend, ct).ConfigureAwait(false)) return;
			}
			else
			{
				await connection.Sink.SendAsync(frame, "CN115 read-only owned inventory snapshot", ct).ConfigureAwait(false);
			}
		}
	}

	public bool EnsureStackablePartitions(CharacterRecord character)
	{
		if (stackables == null)
		{
			return true;
		}
		// Keep every stored address occupied, including unknown and expired items.
		// Targets must be empty in the original snapshot; never reuse another move's source.
		IReadOnlyList<InventoryItemRecord> stored = store.List(character.AccountId, character.Id);
		HashSet<ItemAddress> occupied = stored.Select(item => item.Address).ToHashSet();
		List<(InventoryItemRecord Item, ItemAddress Destination)> moves = new();
		foreach (InventoryItemRecord item in stored.Where(item => item.Address.Space == 0).OrderBy(item => item.Instance))
		{
			if (character.Job == 17 && item.Item == 490041771u && item.Address.Slot > 2 && Stackable(490042807u) != null)
			{
				// Optimistic update. A changed/moved instance is never overwritten; refresh from the store below.
				store.UpgradeImperialKnightBox(character.AccountId, character.Id, item);
				continue;
			}
			PvfContentRecord definition = stackables.FindStackable(item.Item);
			if (definition == null)
			{
				continue;
			}
			PvfStackableInventoryRules.Rule rule;
			try
			{
				rule = PvfStackableInventoryRules.Read(definition);
			}
			catch (InvalidDataException)
			{
				continue;
			}
			// Earlier tutorial grants could occupy the dedicated coin slots.
			bool misplaced = item.Address.Slot is 1 or 2 && item.Item > 2 && Cn115StackableSlots.Space(rule) == 0;
			if (!misplaced && rule.Type != "[quest]" && rule.Type != "[material]")
			{
				continue;
			}
			// Address is authoritative; ordinary moves may leave the redundant state slot stale.
			if (item.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item)
			{
				throw new InvalidDataException("Invalid stored stackable identity during partition normalization");
			}
			if (Cn115StackableSlots.CanPlace(rule, item.Address.Slot, options))
			{
				continue;
			}
			(short first, short last) = Cn115StackableSlots.Range(rule, options);
			int slot = first;
			for (; slot <= last && occupied.Contains(new ItemAddress(0, (short)slot)); slot++)
			{
			}
			if (slot > last)
			{
				// A full consumables tab must not strand the character at login.
				if (misplaced) continue;
				return false;
			}
			ItemAddress destination = new ItemAddress(0, (short)slot);
			occupied.Add(destination);
			moves.Add((item, destination));
		}
		return moves.Count == 0 || store.Relocate(character.AccountId, character.Id, moves);
	}

	public Task SendBagsAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
		=> SendBagsAsync(connection, character, ct, static () => true);

	/// <summary>Preserves the full inventory projection while stopping a superseded request between sends.</summary>
	public Task SendBagsAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<bool> canSend)
		=> SendBagsAsync(connection, character, ct, canSend, includeAncillary: true);

	public async Task SendBagsAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<bool> canSend, bool includeAncillary)
	{
		ArgumentNullException.ThrowIfNull(canSend);
		bool Current() => !ct.IsCancellationRequested && canSend();
		if (!Current()) return;
		EnsureFixedExpirations(character);
		if (!Current()) return;
		EnsureAccountCommonItems(character);
		if (!Current()) return;
		EnsureWeiyangSlots(character);
		if (!Current()) return;
		EnsureEmblemSlots(character);
		if (!Current()) return;
		EnsurePetFoodSlots(character);
		if (!Current()) return;
		EnsureRecipeSlots(character);
		if (!Current()) return;
		EnsureCharmSlots(character);
		if (!Current()) return;
		EnsureCreatureSlots(character);
		if (!Current()) return;
		EnsureEquipmentOptions(character);
		if (!Current()) return;
		if (!EnsureStackablePartitions(character))
		{
			throw new InvalidOperationException("Inventory partition normalization failed; retry after freeing the destination or resolving a concurrent change");
		}
		if (!Current()) return;
		if (includeAncillary && Creatures != null)
		{
			await Creatures.SendListAsync(connection, character, ct, Current);
			if (!Current()) return;
		}
		InventoryCraftState craftView = store.ReadCraftState(character.AccountId, character.Id);
		if (!Current()) return;
		byte[][] array = BuildBags(connection, character, craftView.Items, craftView.Gold);
		// A single guarded flush, with the same individually framed and ordered bag packets.
        if (!Current()) return;
        var batch = new byte[array.Sum(frame => frame.Length)];
        int offset = 0;
        foreach (var part in array)
        {
            part.CopyTo(batch, offset);
            offset += part.Length;
        }
        if (!Current()) return;
        if (batch.Length != 0)
        {
            if (connection.Sink is IGuardedPacketSink guarded)
            {
                if (!await guarded.SendGuardedAsync(batch, "CN115 owned inventory snapshot", Current, ct).ConfigureAwait(false)) return;
            }
            else await connection.Sink.SendAsync(batch, "CN115 owned inventory snapshot", ct).ConfigureAwait(false);
        }
        if (!Current()) return;
        Cn115WeiyangCraftViews.Remember(connection, craftView);
		if (!Current()) return;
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
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(56), 0);
		var activation = new CashEquipmentActivation(inventoryItemRecord, new CashShopDelivery(product.Item, address, array, Array.Empty<byte>(), Array.Empty<byte>()));
		if (ItemsNeverExpire)
		{
			return activation;
		}
		long durationSeconds = checked(product.Raw[3].GetInt64() * 86400 * quantity);
		return activation with { NameTagTerm = (time ?? TimeProvider.System, durationSeconds) };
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
		foreach (InventoryItemRecord item in Items(character).Where(delegate(InventoryItemRecord i)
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
			if (array != null && array.Length > 0 && !array.Contains(PvfWeiyangOddCatalog.Mount.Real, null) && array.Any(delegate(PvfWeiyangOddCatalog.Mount m)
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
		if (array.Any(delegate(PvfWeiyangOddCatalog.Mount m)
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


