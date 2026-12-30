using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentEnhancements(SqliteInventoryStore store, PvfContentStore equipment, PvfContentStore stackables, PvfAmplificationCatalog amplification, Cn115BootstrapOptions? options = null)
{
	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; init; }

	public InventoryUseResult Enchant(CharacterRecord character, string key, byte[] identity, byte[] trailer)
	{
		EquipmentEnhancementCn115.EnchantRequest enchantRequest = EquipmentEnhancementCn115.ParseEnchant(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		IReadOnlyList<InventoryItemRecord> items = store.List(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = RequireItem(items, new ItemAddress(enchantRequest.SourceSpace, enchantRequest.SourceSlot));
		InventoryItemRecord inventoryItemRecord2 = RequireItem(items, new ItemAddress(enchantRequest.TargetSpace, enchantRequest.TargetSlot));
		PvfContentRecord pvfContentRecord = RequireConsumable(inventoryItemRecord);
		if (PvfStackableInventoryRules.Read(pvfContentRecord).Type != "[enchant waste]")
		{
			throw new InvalidDataException("This enchantment requires a different operation");
		}
		JsonElement[] array = PvfEnchantmentRules.Values(pvfContentRecord.Sections, "[monster card id]");
		if (array.Length != 1)
		{
			throw new InvalidDataException("Probabilistic enchantment needs its PVF draw rule");
		}
		PvfEnchantmentRules.Card card = PvfEnchantmentRules.ReadCard(stackables.FindStackable(array[0].GetUInt32()) ?? throw new InvalidDataException("Missing enchantment card"));
		PvfContentRecord target = equipment.FindEquipment(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Target is not equipment");
		if (!PvfEnchantmentRules.Allows(pvfContentRecord, card, target))
		{
			throw new InvalidDataException("Enchantment target restriction");
		}
		byte tier = inventoryItemRecord.State[18];
		if (!card.Tiers.Any((PvfEnchantmentRules.Tier t) => t.Index == tier))
		{
			throw new InvalidDataException("Unknown source enchantment tier");
		}
		EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(inventoryItemRecord2.State)with
		{
			Card = card.Item,
			CardLevel = tier
		};
		return Commit(character, key, identity, inventoryItemRecord2, inventoryItemRecord, 1u, state, EquipmentEnhancementCn115.EnchantSuccess(enchantRequest, trailer));
	}

	// 56.2.17.0: C204 is bag target and material, not the C205 option selector.
	// Window 481, standard equipment mode. A different action selects magic-seal options.
	// The source is a slot, not a client-supplied item ID. Only personal bag pairs are supported.
	public InventoryUseResult AdjustQuality(CharacterRecord character, string key, byte[] identity, Action ensureCurrent)
	{
		if (options == null || identity.Length != 16 || identity[6] != 0 || identity.AsSpan(9).IndexOfAnyExcept((byte)0) >= 0)
			throw new InvalidDataException("Unsupported adjustment space, flags or padding");
		short targetSlot = BinaryPrimitives.ReadInt16LittleEndian(identity);
		uint targetId = BinaryPrimitives.ReadUInt32LittleEndian(identity.AsSpan(2));
		short sourceSlot = BinaryPrimitives.ReadInt16LittleEndian(identity.AsSpan(7));
		if (targetId == 0 || targetSlot < 3 || targetSlot > options.EquipmentBagLastSlot || sourceSlot < 3 || targetSlot == sourceSlot)
			throw new InvalidDataException("Invalid adjustment pair");
		ensureCurrent();
		var previous = store.FindUse(character.AccountId, character.Id, key, identity);
		if (previous != null) return previous;
		var items = store.List(character.AccountId, character.Id);
		var target = RequireItem(items, new ItemAddress(0, targetSlot));
		var source = RequireItem(items, new ItemAddress(0, sourceSlot));
		if (target.Item != targetId || target.Instance == source.Instance || source.Item is not (15 or 490720200))
			throw new InvalidDataException("Stale equipment or unsupported adjustment material");
		var script = RequireConsumable(source);
		var common = PvfConsumableRules.Read(script, options.LocalPermanentItems);
		if (common.Type != "[etc]" || common.MinimumLevel > character.Level || common.CooldownMilliseconds > 0
			|| !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), sourceSlot, options))
			throw new InvalidDataException("Invalid adjustment material");
		var equip = equipment.FindEquipment(targetId) ?? throw new InvalidDataException("Not equipment");
		var rule = PvfEquipmentRules.Read(equip) ?? throw new InvalidDataException("Missing equipment type");
		var rarity = PvfEnchantmentRules.Values(equip.Sections, "[rarity]");
		if (rarity.Length != 1 || !rarity[0].TryGetInt32(out int rank) || rank is < 0 or > 8
			|| rule.Type is not ("[weapon]" or "[coat]" or "[pants]" or "[shoulder]" or "[waist]" or "[shoes]"
				or "[amulet]" or "[ring]" or "[wrist]" or "[support]" or "[magic stone]" or "[earring]" or "[title name]")
			|| Cn115ItemExpiration.IsExpired(target.State, null, DateTimeOffset.UtcNow, options.LocalPermanentItems)
			|| BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(6)) == 999999998u)
			throw new InvalidDataException("Ineligible, expired or maximum-quality target");
		TrainingRestrictions?.RequireAllowed(target, "restrict kaleido", "restrict upgrade");
		JsonElement[] Section(string tag) => PvfEnchantmentRules.Values(script.Sections, tag);
		var action = Section("[action type]");
		int low = 0, high = 99;
		if (source.Item == 490720200)
		{
			var levels = Section("[check usable itemlevel]");
			var exclude = Section("[unused rarity]");
			var types = Section("[usable equip type]");
			var places = Section("[action usable place]");
			if (action.Length != 3 || action[0].GetString() != "[fixed probability kaleido]"
				|| !action[1].TryGetInt32(out low) || low != 80 || !action[2].TryGetInt32(out high) || high != 99
				|| levels.Length != 2 || levels[0].GetInt32() != 1 || levels[1].GetInt32() != 115
				|| rule.MinimumLevel < levels[0].GetInt32() || rule.MinimumLevel > levels[1].GetInt32()
				|| exclude.Length != 1 || exclude[0].GetInt32() != 7 || rank == 7 || rule.Type == "[title name]"
				|| types.Length != 12 || !types.Any(v => v.GetString() == rule.Type) || !places.Any(v => v.GetString() == "[village]"))
				throw new InvalidDataException("Silver adjustment target or PVF gate rejected");
		}
		else if (action.Length != 0) throw new InvalidDataException("Unexpected standard adjustment mode");

		// [SERVER_POLICY] Three independent thousandths in the existing nine-digit quality scalar.
		// Each uses the midpoint of a uniformly selected percentile, avoiding client sentinel seeds.
		// A repeated roll is legal. Grade mode never rewrites seals, options, sockets or title bonuses.
		uint Roll() => checked((uint)(Random.Shared.Next(low, high + 1) * 10 + 5));
		uint quality = Roll() * 1000000u + Roll() * 1000u + Roll();
		byte[] replacement = target.State.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(replacement.AsSpan(6), quality);
		byte[] receipt = new byte[12];
		BinaryPrimitives.WriteUInt32LittleEndian(receipt, source.Item);
		target.State.AsSpan(6, 4).CopyTo(receipt.AsSpan(4));
		BinaryPrimitives.WriteUInt32LittleEndian(receipt.AsSpan(8), quality);
		return store.EnhanceOnce(character.AccountId, character.Id, key, identity, target, replacement,
			new[] { new EquipmentMaterialConsumption(source, 1) }, checked((uint)store.Gold(character.AccountId, character.Id)),
			0, Array.Empty<EquipmentSharedConsumption>(), receipt, ensureCurrentSelection: ensureCurrent)
			?? throw new InvalidDataException("Adjustment inventory changed");
	}

	public InventoryUseResult Purify(CharacterRecord character, string key, byte[] identity, Action ensureCurrent)
	{
		if (identity.Length != 16 || BinaryPrimitives.ReadUInt32LittleEndian(identity.AsSpan(12)) != 0)
			throw new InvalidDataException("Invalid purification shape");
		short targetSlot = BinaryPrimitives.ReadInt16LittleEndian(identity);
		uint targetId = BinaryPrimitives.ReadUInt32LittleEndian(identity.AsSpan(2));
		short sourceSlot = BinaryPrimitives.ReadInt16LittleEndian(identity.AsSpan(6));
		uint sourceId = BinaryPrimitives.ReadUInt32LittleEndian(identity.AsSpan(8));
		if (targetSlot < 0 || sourceSlot < 0 || targetSlot == sourceSlot || targetId == 0 || sourceId == 0)
			throw new InvalidDataException("Invalid purification pair");
		var previous = store.FindUse(character.AccountId, character.Id, key, identity);
		if (previous != null) return previous;
		var items = store.List(character.AccountId, character.Id);
		var target = RequireItem(items, new ItemAddress(0, targetSlot));
		var source = RequireItem(items, new ItemAddress(0, sourceSlot));
		// C19 moves update the address; the redundant slot in the stored core may be stale.
		// RequireItem validates the exact current address and core ID; EnhanceOnce rechecks the snapshot.
		if (source.Item != sourceId || target.Item != targetId || source.Instance == target.Instance
			|| options == null || targetSlot < 3 || targetSlot > options.EquipmentBagLastSlot)
			throw new InvalidDataException("Purification pair changed");
		TrainingRestrictions?.RequireAllowed(target, "restrict amplify");
		var script = RequireConsumable(source);
		var book = amplification.Find(sourceId, "[purify material]") ?? throw new InvalidDataException("Not a purification material");
		var common = PvfConsumableRules.Read(script, options?.LocalPermanentItems ?? false);
		if (common.Type != "[etc]" || common.MinimumLevel > character.Level || common.CooldownMilliseconds <= 0
			|| !Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(script), sourceSlot, options))
			throw new InvalidDataException("Invalid purification material conditions");
		long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
		string timer = common.CooldownGroup is int group ? $"group:{group}" : $"item:{source.Item}";
		var cooldown = new InventoryUseCooldown(timer, now, checked(now + common.CooldownMilliseconds))
			{ CurrentUnixMilliseconds = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
		var actions = PvfEnchantmentRules.Values(script.Sections, "[action type]");
		if (actions.Length != 1 || actions[0].ValueKind != JsonValueKind.String || actions[0].GetString() != "[equipment purify]"
			|| book.Count == 0 || BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(6)) < book.Count)
			throw new InvalidDataException("Unsupported purification action or insufficient material");
		var equip = equipment.FindEquipment(targetId) ?? throw new InvalidDataException("Purification requires equipment");
		var current = EquipmentEnhancementCn115.Read(target.State);
		// [SERVER_POLICY] Only a pending, valueless seal may be resolved. Never overwrite an existing option.
		if (current.AmplifyType != 0x80 || current.AmplifyValue != 0)
			throw new InvalidDataException("Equipment has no pending purification");
		// [SERVER_POLICY] Equal draw across the four assignable PVF options, not the ALL/RANDOM sentinels.
		var optionsForDraw = amplification.SelectableOptions;
		if (optionsForDraw.Count != 4 || !optionsForDraw.Select(o => (int)o.Option).SequenceEqual(new[] { 1, 2, 3, 4 }))
			throw new InvalidDataException("Unexpected purification option table");
		var pick = optionsForDraw[Random.Shared.Next(optionsForDraw.Count)].Option;
		string rarity = amplification.RequireAmplifiable(equip, pick);
		var result = current with { AmplifyType = pick, AmplifyValue = amplification.InitialValue(pick, rarity) };
		// The durable receipt records the new option; only the verified inventory projection goes on the wire.
		byte[] receipt = new byte[3];
		receipt[0] = pick;
		BinaryPrimitives.WriteUInt16LittleEndian(receipt.AsSpan(1), result.AmplifyValue);
		return store.EnhanceOnce(character.AccountId, character.Id, key, identity, target,
			EquipmentEnhancementCn115.Apply(target.State, result), new[] { new EquipmentMaterialConsumption(source, book.Count) },
			checked((uint)store.Gold(character.AccountId, character.Id)), 0, Array.Empty<EquipmentSharedConsumption>(), receipt,
			cooldown: cooldown, ensureCurrentSelection: ensureCurrent)
			?? throw new InvalidDataException("Purification items changed or are on cooldown");
	}

	public InventoryUseResult Invest(CharacterRecord character, string key, byte[] identity, byte[] trailer)
	{
		EquipmentEnhancementCn115.InvestRequest investRequest = EquipmentEnhancementCn115.ParseInvest(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		IReadOnlyList<InventoryItemRecord> items = store.List(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = RequireItem(items, new ItemAddress(0, investRequest.SourceSlot));
		InventoryItemRecord inventoryItemRecord2 = RequireItem(items, new ItemAddress((byte)investRequest.TargetSpace, investRequest.TargetSlot));
		if (inventoryItemRecord.Item != investRequest.SourceItem || inventoryItemRecord2.Item != investRequest.TargetItem)
		{
			throw new InvalidDataException("Enhancement item identity changed");
		}
		TrainingRestrictions?.RequireAllowed(inventoryItemRecord2, "restrict amplify");
		PvfContentRecord source = RequireConsumable(inventoryItemRecord);
		PvfAmplificationCatalog.Book book = amplification.Find(inventoryItemRecord.Item) ?? throw new InvalidDataException($"Item {inventoryItemRecord.Item} is not registered as an amplification book");
		if (book.Kind == "[multi item random invest upgrade option]")
		{
			throw new InvalidDataException("Batch random amplification has no decoded request layout yet");
		}
		PvfContentRecord script = equipment.FindEquipment(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Target is not equipment");
		string rarity = amplification.RequireAmplifiable(script, investRequest.Option);
		if (book.Option != "[all]" && book.Option != amplification.Option(investRequest.Option))
		{
			throw new InvalidDataException("Book does not allow selected attribute");
		}
		EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(inventoryItemRecord2.State);
		if (state.AmplifyType == 0x80) throw new InvalidDataException("Purify sealed equipment before investing");
		bool num = book.Kind == "[random invest upgrade option]";
		if (!num && state.Reinforcement != 0)
		{
			throw new InvalidDataException("Equipment already has a reinforcement or amplification level");
		}
		if (book.Kind == "[invest option]" && state.AmplifyType != 0)
		{
			throw new InvalidDataException("Equipment is already amplified; use a reinvest book");
		}
		if (book.Kind != "[invest option]" && state.AmplifyType != 0 && state.AmplifyType == investRequest.Option)
		{
			throw new InvalidDataException("This book cannot reassign the attribute the equipment already has");
		}
		byte reinforcement = state.Reinforcement;
		if (num)
		{
			if (investRequest.Action != 2)
			{
				throw new InvalidDataException($"Random amplification needs action {2}, got {investRequest.Action}");
			}
			reinforcement = PvfAmplificationCatalog.Roll(PvfAmplificationCatalog.RandomLevels(source), Random.Shared);
		}
		state = state with
		{
			Reinforcement = reinforcement,
			AmplifyType = investRequest.Option,
			AmplifyValue = amplification.InitialValue(investRequest.Option, rarity)
		};
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		if (num2 < book.Count)
		{
			throw new InvalidDataException("Insufficient books");
		}
		return Commit(character, key, identity, inventoryItemRecord2, inventoryItemRecord, book.Count, state, EquipmentEnhancementCn115.InvestSuccess(investRequest, num2 - book.Count, state, trailer));
	}

	private InventoryUseResult Commit(CharacterRecord character, string key, byte[] identity, InventoryItemRecord target, InventoryItemRecord source, uint count, EquipmentEnhancementCn115.State state, byte[] response)
	{
		return store.EnhanceOnce(character.AccountId, character.Id, key, identity, target, EquipmentEnhancementCn115.Apply(target.State, state), new global::_003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(source, count)), checked((uint)store.Gold(character.AccountId, character.Id)), 0u, Array.Empty<EquipmentSharedConsumption>(), response) ?? throw new InvalidDataException("Equipment or material changed before enhancement commit");
	}

	private static InventoryItemRecord RequireItem(IReadOnlyList<InventoryItemRecord> items, ItemAddress address)
	{
		InventoryItemRecord inventoryItemRecord = items.SingleOrDefault((InventoryItemRecord i) => i.Address == address) ?? throw new InvalidDataException("Missing owned enhancement item");
		if (inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item)
		{
			throw new InvalidDataException("Invalid enhancement item state");
		}
		return inventoryItemRecord;
	}

	private PvfContentRecord RequireConsumable(InventoryItemRecord item)
	{
		PvfContentRecord? obj = stackables.FindStackable(item.Item) ?? throw new InvalidDataException("Source is not a consumable");
		PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(obj);
		if (BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) == 0 || Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, options?.LocalPermanentItems ?? false))
		{
			throw new InvalidDataException("Enhancement consumable is empty or expired");
		}
		return obj;
	}
}
