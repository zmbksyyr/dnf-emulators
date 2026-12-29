using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Game.Diagnostics;
using Microsoft.Data.Sqlite;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Creatures(SqliteCreatureStore store, Cn115Inventory inventory, PvfCreatureGrowthCatalog catalog, Cn115BootstrapOptions options)
{
	private sealed class SessionClock
	{
        public long Account;
		public long Character;
        public long SelectionEpoch;
        public string? OperationToken;
        public byte[]? Keys;

		public string Key = "";

		public long LastObserved;
	}

	private readonly ConditionalWeakTable<GameConnectionState, SessionClock> clocks = new ConditionalWeakTable<GameConnectionState, SessionClock>();

	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public IReadOnlyDictionary<long, CreatureState> States(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items)
        => States(character, items, null);

    private IReadOnlyDictionary<long, CreatureState> States(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, Action? ensureCurrent)
	{
		return store.EnsureValidated(ensureCurrent, character.AccountId, character.Id, (from p in items.Select((InventoryItemRecord i) => (Item: i, Rule: catalog.Find(i.Item))).Where<(InventoryItemRecord Item, PvfCreatureGrowthCatalog.Rule Rule)>(delegate((InventoryItemRecord Item, PvfCreatureGrowthCatalog.Rule Rule) p)
			{
				PvfCreatureGrowthCatalog.Rule item = p.Rule;
				return (object)item != null && !item.Egg;
			})
			select new CreatureIdentity(p.Item.Instance, p.Item.Item, p.Rule.InitialExperience)).ToArray());
	}

	/// <summary>
	/// Checks a PVF creature quest gate against the character's currently owned
	/// and hatched creatures. Eggs do not satisfy a kind/level requirement.
	/// </summary>
	private IReadOnlyDictionary<long, uint> QuestExperience(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items)
		=> store.ReadOwnedExperience(character.AccountId, character.Id, items
			.Select(item => (Item: item, Rule: catalog.Find(item.Item)))
			.Where(pair => pair.Rule is { Egg: false })
			.Select(pair => new CreatureIdentity(pair.Item.Instance, pair.Item.Item, pair.Rule!.InitialExperience)).ToArray());

	public bool HasSpeciesAtLeastLevel(CharacterRecord character, int species, int minimumLevel)
	{
		if (species < 0 || minimumLevel < 0) return false;
		IReadOnlyList<InventoryItemRecord> items = inventory.Items(character);
		IReadOnlyDictionary<long, uint> experience = QuestExperience(character, items);
		return items.Any(item => experience.TryGetValue(item.Instance, out uint xp)
			&& catalog.Find(item.Item) is { Egg: false } rule && rule.Species == species
			&& catalog.Level(xp, rule) >= minimumLevel);
	}

	public bool HasUniqueSpeciesAtLeastLevel(CharacterRecord character, int species, int minimumLevel)
	{
		if (species < 0 || minimumLevel < 0) return false;
		IReadOnlyList<InventoryItemRecord> items = inventory.Items(character);
		IReadOnlyDictionary<long, uint> experience = QuestExperience(character, items);
		return items.Count(item => experience.TryGetValue(item.Instance, out uint xp)
			&& catalog.Find(item.Item) is { Egg: false } rule && rule.Species == species
			&& catalog.Level(xp, rule) >= minimumLevel) == 1;
	}

	/// <summary>
	/// Resolves the single owned creature that a PVF evolution quest may mutate.
	/// The current client request carries only the quest id, so silently choosing
	/// one of several matching instances would make the result non-deterministic.
	/// Ambiguous ownership is therefore rejected until a client selection wire is
	/// recovered; a single exact match is safe to commit in the quest transaction.
	/// </summary>
	public CreatureEvolutionChange PlanEvolution(CharacterRecord character, PvfCreatureEvolutionRule evolution)
	{
		ArgumentNullException.ThrowIfNull(evolution);
		IReadOnlyList<InventoryItemRecord> items = inventory.Items(character);
		IReadOnlyDictionary<long, CreatureState> states = States(character, items);
		InventoryItemRecord[] owned = items
			.Where(static item => item.State.Length == 212 && item.Sockets.Length == 0 && item.Auxiliary.Length == 0 && (item.Fusion?.Length ?? 0) == 0)
			.Where(item =>
			{
				PvfCreatureGrowthCatalog.Rule? rule = catalog.Find(item.Item);
				return rule is { Egg: false }
					&& states.TryGetValue(item.Instance, out CreatureState? state)
					&& rule.Species == evolution.SourceSpecies
					&& catalog.Level(state.Experience, rule) >= evolution.MinimumLevel;
			})
			.ToArray();
		if (owned.Length == 0)
		{
			throw new InvalidDataException("Creature evolution has no unique eligible owned instance");
		}
		if (owned.Length != 1)
		{
			throw new InvalidDataException("Creature evolution has ambiguous owned instances");
		}
		InventoryItemRecord source = owned[0];
		uint output = catalog.ResolveEvolutionOutput(evolution, source.Item);
		PvfCreatureGrowthCatalog.Rule targetRule = catalog.Find(output) ?? throw new InvalidDataException("Missing creature output rule");
		byte[] outputState = source.State.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(outputState.AsSpan(2), targetRule.Item);
		return new CreatureEvolutionChange(source.Instance, source.Item, targetRule.Item, source.State.ToArray(), outputState, targetRule.InitialExperience);
	}

	public bool CanPlanEvolution(CharacterRecord character, PvfCreatureEvolutionRule evolution)
	{
		try
		{
			_ = PlanEvolution(character, evolution);
			return true;
		}
		catch (InvalidDataException)
		{
			return false;
		}
	}

	private static uint ReadExperience(byte[] state)
	{
		if (state.Length != 212)
		{
			throw new InvalidDataException("Creature state has an invalid length");
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(6));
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

	/// <summary>
	/// Identifies the PVF creature-egg variant of the general ETC use request.
	/// Action 198 is shared with skin-registration items, so route it by the
	/// actual owned item in the creature bag instead of treating every 198 as
	/// a skin ticket.
	/// </summary>
	public bool IsEggUseRequest(CharacterRecord character, EtcItemCn115.Request request)
	{
		if (request.Action != 198 || request.SourceSpace != 7 || request.SourceSlot < 0)
		{
			return false;
		}
		InventoryItemRecord? source = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.SourceSpace, request.SourceSlot));
		PvfCreatureGrowthCatalog.Rule? rule = source == null ? null : catalog.Find(source.Item);
		return rule is { Egg: true, Output: > 0 };
	}

	public byte WornLevel(CharacterRecord character)
	{
		InventoryItemRecord attributes = Cn115EquipmentSlots.SelectCreature(inventory.Items(character)).Attributes;
		if ((object)attributes == null || !Hatched(attributes.Item))
		{
			return 0;
		}
		return Entry(States(character, new global::_003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(attributes))[attributes.Instance]).Level;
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
			return CreatureWorldCn115.Apply(tail, 0u, default(ReadOnlySpan<byte>));
		}
		CreatureState state = States(character, new global::_003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(attributes))[attributes.Instance];
		InventoryItemRecord appearance = creatureSelection.Appearance;
		uint item = (((object)appearance != null && Hatched(appearance.Item)) ? appearance.Item : attributes.Item);
		return CreatureWorldCn115.Apply(tail, item, Entry(state).Name);
	}

	public CreatureExperienceGrant? Prepare(CharacterRecord character, QuestAdventureState run)
	{
		if (run.Profile.NoFatigue || run.Profile.DisableExperience || run.Profile.IsWeiyang || run.Profile.CinematicScene > 0 || run.Legion != null || run.Raid != null)
		{
			return null;
		}
		uint num = checked((uint)(from v in run.Visited
			where v.Layer == -1
			select v.Room).Distinct().Count());
		if (num == 0)
		{
			return null;
		}
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 26) && Hatched(i.Item));
		if ((object)inventoryItemRecord == null)
		{
			return null;
		}
		CreatureState creatureState = States(character, new global::_003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(inventoryItemRecord))[inventoryItemRecord.Instance];
		PvfCreatureGrowthCatalog.Rule rule = catalog.Find(inventoryItemRecord.Item);
		if (creatureState.Satiety != 0 && creatureState.Experience < rule.MaximumExperience)
		{
			return new CreatureExperienceGrant(inventoryItemRecord.Instance, inventoryItemRecord.Item, num, rule.MaximumExperience);
		}
		return null;
	}

	public async Task SendListAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
		=> await SendListAsync(connection, character, ct, static () => true);

	/// <summary>Stops a multi-frame creature-list projection when its connection context is superseded.</summary>
	public async Task SendListAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct, Func<bool> canSend)
	{
		ArgumentNullException.ThrowIfNull(canSend);
		bool Current() => canSend();
		if (!Current())
		{
			return;
		}
		IReadOnlyList<InventoryItemRecord> items = inventory.Items(character);
		CreatureGrowthCn115.Entry[] source = States(character, items).Values.OrderBy((CreatureState s) => s.Key).Select(Entry).ToArray();
		if (!Current())
		{
			return;
		}
		if (source.Length == 0)
		{
			// 没有宠物时也必须回一帧空列表，否则客户端列表状态永远不结束
			await Send(connection, 105, CreatureGrowthCn115.List(Array.Empty<CreatureGrowthCn115.Entry>()), ct);
			if (!Current())
			{
				return;
			}
			return;
		}
		foreach (CreatureGrowthCn115.Entry[] item in source.Chunk(255))
		{
			if (!Current())
			{
				return;
			}
			await Send(connection, 105, CreatureGrowthCn115.List(item), ct);
			if (!Current())
			{
				return;
			}
		}
	}

	public async Task SendGrowthAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 26) && Hatched(i.Item));
		if ((object)inventoryItemRecord != null)
		{
			await Send(connection, 102, CreatureGrowthCn115.Growth(Entry(States(character, new global::_003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(inventoryItemRecord))[inventoryItemRecord.Instance])), ct);
		}
	}

	private static Task Send(GameConnectionState c, ushort op, byte[] body, CancellationToken ct)
	{
		return c.Sink.SendAsync(GamePacketCn115.Seal(0, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, body, encrypt: true)), "CN115 saved creature growth", ct);
	}

	// [SERVER_POLICY] Current expitem scripts author no amount or selected-target wire.
	// Grant 1000 XP to the equipped hatched creature, capped at its PVF maximum.
	// Satiety is preserved. PVF job, level, expiry and cooldown restrictions apply.
	public const uint ExperienceItemAmount = 1000;

	public InventoryUseResult UseExperienceItem(CharacterRecord character, SqliteInventoryStore items, PvfContentRecord script,
		InventoryItemRecord source, StackableUseCn115.Request request, string key, byte[] identity, DateTimeOffset now,
		Action? ensureCurrentSelection = null)
	{
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
		if (rule.Type != "[creature expitem]" || request.Space != 0 || source.Address != new ItemAddress(0, request.Slot)
			|| request.Item != source.Item || source.State.Length != 212 || source.Sockets.Length != 0 || source.Auxiliary.Length != 0
			|| (source.Fusion?.Length ?? 0) != 0 || rule.UnhandledSections.Length != 0 || rule.Package.Length != 0
			|| rule.Hp != null || rule.Mp != null || rule.Cure != null || rule.Sanity != null
			|| !script.Sections.TryGetProperty("[stackable type]", out JsonElement types) || types.GetArrayLength() != 1
			|| types[0].GetArrayLength() != 2 || !types[0][1].TryGetInt32(out int subtype) || subtype != 0
			|| !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), request.Slot, options)
			|| character.Level < rule.MinimumLevel
			|| (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains(inventory.JobToken(character)))
			|| Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire))
			throw new InvalidDataException("Unsupported creature experience item or restriction");
		uint count = BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6));
		if (count == 0 || (rule.StackLimit.HasValue && count > rule.StackLimit.Value))
			throw new InvalidDataException("Invalid creature experience item count");
		InventoryItemRecord target = inventory.Items(character).SingleOrDefault(i => i.Address == new ItemAddress(3, 26) && Hatched(i.Item))
			?? throw new InvalidDataException("No equipped hatched creature for experience item");
		PvfCreatureGrowthCatalog.Rule growth = catalog.Find(target.Item) ?? throw new InvalidDataException("Missing creature growth rule");
		CreatureState state = States(character, new[] { target }, ensureCurrentSelection)[target.Instance];
		if (state.Experience >= growth.MaximumExperience)
			throw new InvalidDataException("Creature already has maximum experience");
		uint experience = checked((uint)Math.Min((ulong)growth.MaximumExperience, (ulong)state.Experience + ExperienceItemAmount));
		byte[]? remaining = count == 1 ? null : source.State.ToArray();
		if (remaining != null) BinaryPrimitives.WriteUInt32LittleEndian(remaining.AsSpan(6), count - 1);
		long at = now.ToUnixTimeMilliseconds();
		string cooldownKey = rule.CooldownGroup.HasValue ? $"group:{rule.CooldownGroup.Value}" : $"item:{source.Item}";
		void ValidateNewUse()
		{
			ensureCurrentSelection?.Invoke();
			if (Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, Clock.GetUtcNow(), inventory.ItemsNeverExpire))
				throw new InvalidDataException("Creature experience item expired before commit");
		}
		return items.UseOnceValidated(ValidateNewUse, character.AccountId, character.Id, key, identity, source, remaining,
			Array.Empty<InventoryGrant>(), StackableUseCn115.BuildSuccess(request),
			cooldown: new InventoryUseCooldown(cooldownKey, at, checked(at + rule.CooldownMilliseconds))
			{ CurrentUnixMilliseconds = () => Clock.GetUtcNow().ToUnixTimeMilliseconds() },
			creatureExperience: new CreatureExperienceChange(target.Instance, target.Item, state.Experience, experience, growth.MaximumExperience, target.State.ToArray()),
			ensureCurrentSelection: ensureCurrentSelection) ?? throw new InvalidDataException("Creature experience state changed or item is on cooldown");
	}

	public InventoryUseResult Feed(CharacterRecord character, SqliteInventoryStore items, PvfContentRecord script, InventoryItemRecord source, StackableUseCn115.Request request, string key, byte[] identity, DateTimeOffset now, Action? ensureCurrentSelection = null)
	{
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
		if (rule.Type != "[feed]" || request.Space != 7 || source.Address != new ItemAddress(7, request.Slot) || request.Item != source.Item || source.State.Length != 212 || !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), request.Slot, options) || Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, now, inventory.ItemsNeverExpire) || rule.UnhandledSections.Any(delegate(string s)
		{
			bool flag = ((s == "[creature minimum level]" || s == "[int data]") ? true : false);
			return !flag;
		}) || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && !rule.Jobs.Contains<string>(inventory.JobToken(character))))
		{
			throw new InvalidDataException("Unsupported creature food or source");
		}
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(3, 26) && Hatched(i.Item)) ?? throw new InvalidDataException("No equipped creature to feed");
		CreatureState creatureState = States(character, new global::_003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(inventoryItemRecord))[inventoryItemRecord.Instance];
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
		object key2;
		if (cooldownGroup.HasValue)
		{
			int valueOrDefault = cooldownGroup.GetValueOrDefault();
			key2 = $"group:{valueOrDefault}";
		}
		else
		{
			key2 = $"item:{source.Item}";
		}
		void ValidateNewFeedUse()
		{
			DateTimeOffset feedNow = Clock.GetUtcNow();
			ensureCurrentSelection?.Invoke();
			if (Cn115ItemExpiration.IsExpired(source.State, rule.ExpirationLocal, feedNow, inventory.ItemsNeverExpire))
				throw new InvalidDataException("Creature food expired before commit");
		}
		return items.UseOnceValidated(ValidateNewFeedUse, accountId, id, key, identity, source, array, rewards, response,
			cooldown: new InventoryUseCooldown((string)key2, num3, checked(num3 + rule.CooldownMilliseconds))
			{ CurrentUnixMilliseconds = () => Clock.GetUtcNow().ToUnixTimeMilliseconds() },
			creatureSatiety: new CreatureSatietyChange(inventoryItemRecord.Instance, inventoryItemRecord.Item, creatureState.Satiety, 100),
			ensureCurrentSelection: ensureCurrentSelection) ?? throw new InvalidDataException("Creature food state changed or is on cooldown");
	}

	public bool? TryHatchOnEquip(CharacterRecord character, ItemMoveCn115.Request request, IReadOnlyList<InventoryItemRecord> owned, string? operationKey)
		=> TryHatchOnEquip(character, request, owned, operationKey, null);

	public bool? TryHatchOnEquip(CharacterRecord character, ItemMoveCn115.Request request, IReadOnlyList<InventoryItemRecord> owned, string? operationKey, Action? ensureCurrentSelection)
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
					void ValidateNewHatch()
					{
						DateTimeOffset now = Clock.GetUtcNow();
						ensureCurrentSelection?.Invoke();
						if (Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, null, now, inventory.ItemsNeverExpire))
							throw new InvalidDataException("Creature egg expired before equip commit");
					}
					return store.HatchAndEquipValidated(ValidateNewHatch, ensureCurrentSelection, character.AccountId, character.Id, operationKey ?? $"hatch-equip:{inventoryItemRecord.Instance}", ItemMoveCn115.BuildRequest(request), inventoryItemRecord, rule2.Item, array, rule2.InitialExperience, inventoryItemRecord2);
				}
			}
		}
		return false;
	}

	/// <summary>
	/// Handles the PVF creature-egg direct-use action (C507/action 125).
	/// The egg is a creature equipment row in space 7, not a stackable item.  The
	/// direct-use operation therefore atomically replaces that same row with the
	/// verified PVF output while retaining its state/options, then lets the normal
	/// creature projection create the growth row on the next inventory snapshot.
	/// </summary>
	public InventoryUseResult UseEgg(CharacterRecord character, string operationKey, byte[] identity)
		=> UseEgg(character, operationKey, identity, null);

	public InventoryUseResult UseEgg(CharacterRecord character, string operationKey, byte[] identity, Action? ensureCurrentSelection)
	{
		ensureCurrentSelection?.Invoke();
		EtcItemCn115.Request request = EtcItemCn115.Parse(identity);
		if ((request.Action != 125 && request.Action != 198) || request.SourceSpace != 7 || request.SourceSlot < 0)
		{
			throw new InvalidDataException("Unsupported creature egg source");
		}
		InventoryUseResult? replay = inventory.PersistenceStore.FindUse(character.AccountId, character.Id, operationKey, identity);
		if ((object)replay != null)
		{
			return replay;
		}
		InventoryItemRecord source = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.SourceSpace, request.SourceSlot)) ?? throw new InvalidDataException("Missing owned creature egg");
		PvfCreatureGrowthCatalog.Rule rule = catalog.Find(source.Item) ?? throw new InvalidDataException("Missing creature egg PVF rule");
		if (!rule.Egg || rule.Output == 0)
		{
			throw new InvalidDataException("Source is not a hatchable creature egg");
		}
		PvfCreatureGrowthCatalog.Rule output = catalog.Find(rule.Output) ?? throw new InvalidDataException("Missing creature output PVF rule");
		if (output.Egg || source.State.Length != 212 || source.Sockets.Length != 0 || source.Auxiliary.Length != 0 || (source.Fusion != null && source.Fusion.Length != 0) || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) != source.Item || (!inventory.ItemsNeverExpire && Cn115ItemExpiration.IsExpired(source.State, null, Clock.GetUtcNow(), permanent: false)))
		{
			throw new InvalidDataException("Creature egg state is not hatchable");
		}
		byte[] grownState = source.State.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(grownState.AsSpan(2), output.Item);
		void ValidateNewEggUse()
		{
			DateTimeOffset now = Clock.GetUtcNow();
			ensureCurrentSelection?.Invoke();
			if (!inventory.ItemsNeverExpire && Cn115ItemExpiration.IsExpired(source.State, null, now, permanent: false))
				throw new InvalidDataException("Creature egg expired before commit");
		}
		return inventory.PersistenceStore.UseOnceValidated(ValidateNewEggUse, character.AccountId, character.Id, operationKey, identity, source, null,
			new global::_003C_003Ez__ReadOnlySingleElementList<InventoryGrant>(new InventoryGrant(output.Item, source.Address, grownState)),
			EtcItemCn115.Result(request, 0), stackUpdates: null, cooldown: null, premiums: null, nowSeconds: 0L,
			materials: null, adventure: null, travel: null, sharedMaterials: null, skinUnlock: null, specialDungeon: null,
			mail: null, fullDeliveries: null, watcherGauge: null, arbitratorProgress: null, quotaCredit: null,
			asrahanLibraryProgress: null, dungeonUsage: null, creatureSatiety: null, rosterBackground: null,
			fatigueRecovery: null, equipmentSlotUnlock: 0, boostUpTraining: null, boostUpTrainingExpected: null,
			auctionPublishEscrow: null, ensureCurrentSelection: ensureCurrentSelection)
			?? throw new InvalidDataException("Creature egg changed before hatch");
	}


	internal static string EggUseKey(string instance, GameConnectionState connection, CharacterRecord character,
		Cn115TitleSync.SelectionToken selection, long sequence, ushort opcode, uint action)
		=> "egg:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
			$"{instance}:{connection.ConnectionId}:{character.AccountId}:{character.Id}:{selection.Epoch}:{sequence}:{opcode}:{action}")));

	internal async Task HandleEggUseAsync(GameConnectionState connection, CharacterRecord character, ushort opcode,
		byte[] identity, string operationKey, byte[] keys, string? sessionToken,
		Cn115TitleSync.SelectionToken selection, IProtocolLog log, CancellationToken requestCancellation)
	{
		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation, selection.Cancellation, connection.Disconnected);
		CancellationToken ct = lifetime.Token;
		bool Current() => !ct.IsCancellationRequested
			&& connection.Session.State == SessionState.CharacterSelected
			&& Cn115TitleSync.IsCurrentSelection(connection, character.AccountId, character.Id, selection)
			&& ReferenceEquals(connection.Session.Token, sessionToken)
			&& ReferenceEquals(connection.LiveCn115KeyMaterial, keys);
		void EnsureCurrent()
		{
			ct.ThrowIfCancellationRequested();
			if (!Current()) throw new OperationCanceledException("Creature egg selection changed before commit");
		}
		using var projection = connection.GuardRequestProjection(keys, Current);
		try
		{
			if (!Current()) return;
			InventoryUseResult used;
			try
			{
				used = UseEgg(character, operationKey, identity, EnsureCurrent);
			}
			catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
			{
				if (!Current()) return;
				log.Write(ProtocolLogLevel.Warn, "CREATURE", $"C{opcode} egg not consumed: {ex.Message}", connection.ConnectionId);
				byte[] rejected = opcode == CreatureEggCn115.Command ? CreatureEggCn115.Result(CreatureEggCn115.Rejected)
					: EtcItemCn115.Result(EtcItemCn115.Parse(identity), options.AvatarChangeFailureCode);
				await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
					Cn115PacketCipher.Transform(keys, opcode, rejected, true)), "CN115 creature egg rejected", ct).ConfigureAwait(false);
				return;
			}
			if (!Current()) return;
			byte[] response = opcode == CreatureEggCn115.Command ? CreatureEggCn115.Result() : used.Response;
			await connection.Sink.SendAsync(GamePacketCn115.Seal(1, opcode,
				Cn115PacketCipher.Transform(keys, opcode, response, true)), "CN115 creature egg hatch committed", ct).ConfigureAwait(false);
			if (!Current()) return;
			await inventory.SendBagsAsync(connection, character, ct, Current).ConfigureAwait(false);
			if (!Current()) return;
			await inventory.RefreshAsync(connection, character, ct, Current).ConfigureAwait(false);
			log.Write(ProtocolLogLevel.Info, "CREATURE", $"C{opcode} egg hatch committed replay={used.Replayed}", connection.ConnectionId);
		}
		catch (OperationCanceledException) when (!requestCancellation.IsCancellationRequested && !Current())
		{
			// A committed receipt remains authoritative; no stale response crosses selection/key changes.
		}
	}

    public async Task TickAsync(GameConnectionState connection, ICharacterStore characters, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character)
        {
            if (connection.Session.State != SessionState.CharacterSelected) clocks.Remove(connection);
            return;
        }
        var selection = Cn115TitleSync.CaptureSelection(connection);
        string? operationToken = connection.Session.Token;
        byte[]? keys = connection.LiveCn115KeyMaterial;
        bool Current() => !ct.IsCancellationRequested
            && Cn115TitleSync.IsCurrentSelection(connection, account, character, selection)
            && ReferenceEquals(connection.Session.Token, operationToken)
            && ReferenceEquals(connection.LiveCn115KeyMaterial, keys);
        void EnsureCurrent()
        {
            if (!Current()) throw new OperationCanceledException("Creature tick selection superseded");
        }
        if (!Current()) return;
        CharacterRecord? owner = characters.Find(account, character);
        if (owner == null || keys is not { Length: 334 }) return;
        try
        {
            long now = Clock.GetUtcNow().ToUnixTimeSeconds();
            SessionClock clock = clocks.GetOrCreateValue(connection);
            if (clock.Account != account || clock.Character != character || clock.SelectionEpoch != selection.Epoch
                || !ReferenceEquals(clock.OperationToken, operationToken) || !ReferenceEquals(clock.Keys, keys))
            {
                string key = Guid.NewGuid().ToString("N");
                if (store.BeginSessionValidated(EnsureCurrent, account, character, key, now))
                {
                    clock.Account = account;
                    clock.Character = character;
                    clock.SelectionEpoch = selection.Epoch;
                    clock.OperationToken = operationToken;
                    clock.Keys = keys;
                    clock.Key = key;
                    clock.LastObserved = now;
                }
                return;
            }
            if (now <= clock.LastObserved || !Current()) return;
            IReadOnlyList<InventoryItemRecord> source = inventory.Items(owner);
            InventoryItemRecord[] pets = source.Where(i => (i.Address.Space == 3 || i.Address.Space == 7) && Hatched(i.Item)).ToArray();
            IReadOnlyDictionary<long, CreatureState> states = States(owner, pets, EnsureCurrent);
            InventoryItemRecord? worn = pets.SingleOrDefault(p => p.Address == new ItemAddress(3, 26));
            bool CanConsume(InventoryItemRecord food)
            {
                PvfContentRecord? script = inventory.Stackable(food.Item);
                if (script == null || worn == null) return false;
                PvfConsumableRules.Rule rule = PvfConsumableRules.Read(script, inventory.ItemsNeverExpire);
                int minimum = script.Sections.TryGetProperty("[creature minimum level]", out var value) ? value[0][0].GetInt32() : 0;
                return minimum >= 0 && catalog.Level(states[worn.Instance].Experience, catalog.Find(worn.Item)) >= minimum
                    && rule.Type == "[feed]"
                    && !rule.UnhandledSections.Any(s => s != "[creature minimum level]" && s != "[int data]")
                    && !Cn115ItemExpiration.IsExpired(food.State, rule.ExpirationLocal, Clock.GetUtcNow(), inventory.ItemsNeverExpire);
            }
            Dictionary<long, InventoryItemRecord> foods = source
                .Where(i => i.Address.Space == 7 && i.Address.Slot >= 376 && i.Address.Slot <= 431)
                .Where(CanConsume).ToDictionary(i => i.Instance);
            QuestAdventureState? run = connection.QuestAdventure;
            CreatureLoyaltyResult result = store.AdvanceValidated(Current, CanConsume, true, worn,
                worn == null ? null : states[worn.Instance].Experience,
                account, character, clock.Key, now, run != null && run.Loaded && !run.Settled,
                pets.Select(p => p.Item).ToHashSet(), foods);
            if (!result.Accepted) return;
            clock.LastObserved = now;
            if (!Current()) return;
            using var scope = connection.GuardRequestProjection(keys, Current);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, selection.Cancellation, connection.Disconnected);
            if (result.Fed) await inventory.SendBagsAsync(connection, owner, linked.Token, Current);
            else if (result.Changed) await SendListAsync(connection, owner, linked.Token, Current);
        }
        catch (OperationCanceledException) when (!Current())
        {
            // A superseded projection must not undo an already committed Tick.
        }
    }
}
