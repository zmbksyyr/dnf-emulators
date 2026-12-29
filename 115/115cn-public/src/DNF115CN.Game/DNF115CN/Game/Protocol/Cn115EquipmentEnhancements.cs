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
	public PvfBoostUpTrainingItemRestrictions? TrainingRestrictions { get; set; }

	public Cn115Inventory? Inventory { get; set; }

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
		if (inventoryItemRecord.Instance == inventoryItemRecord2.Instance
			|| inventoryItemRecord2.State[13] != 0
			|| inventoryItemRecord2.State[109] != 0
			|| inventoryItemRecord2.State[19] > 4
			|| Cn110InventorySortLocks.Locked(inventoryItemRecord2.State)
			|| Cn115ItemExpiration.IsExpired(inventoryItemRecord2.State, null, DateTimeOffset.UtcNow, options?.LocalPermanentItems ?? false))
		{
			throw new InvalidDataException("Enchantment target is sealed, locked, unpurified or expired");
		}
		TrainingRestrictions?.RequireAllowed(inventoryItemRecord2, "restrict enchant");
		PvfContentRecord pvfContentRecord = RequireConsumable(inventoryItemRecord);
		if (PvfStackableInventoryRules.Read(pvfContentRecord).Type != "[enchant waste]")
		{
			throw new InvalidDataException("This enchantment requires a different operation");
		}
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(pvfContentRecord, options?.LocalPermanentItems ?? false);
		if (character.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && Inventory != null && !rule.Jobs.Contains(Inventory.JobToken(character))))
		{
			throw new InvalidDataException("Character does not meet bead requirements");
		}
		JsonElement[] dropProbs = PvfEnchantmentRules.Values(pvfContentRecord.Sections, "[monster card id drop prob]");
		JsonElement[] cardIds = PvfEnchantmentRules.Values(pvfContentRecord.Sections, "[monster card id]");
		uint selectedCardId;
		if (dropProbs.Length >= 2 && dropProbs.Length % 2 == 0)
		{
			List<(uint CardId, int Weight)> weighted = new();
			long totalWeight = 0;
			for (int i = 0; i < dropProbs.Length; i += 2)
			{
				if (dropProbs[i].ValueKind != JsonValueKind.Number || !dropProbs[i].TryGetUInt32(out uint cardId) ||
					dropProbs[i + 1].ValueKind != JsonValueKind.Number || !dropProbs[i + 1].TryGetInt32(out int weight))
				{
					throw new InvalidDataException("Invalid probabilistic enchantment card row");
				}
				if (cardId != 0 && weight > 0)
				{
					weighted.Add((cardId, weight));
					totalWeight = checked(totalWeight + weight);
				}
			}
			if (totalWeight <= 0)
			{
				throw new InvalidDataException("Probabilistic enchantment has no valid card weights");
			}
			long roll = Random.Shared.NextInt64(totalWeight);
			selectedCardId = weighted[^1].CardId;
			foreach ((uint cardId, int weight) in weighted)
			{
				if (roll < weight)
				{
					selectedCardId = cardId;
					break;
				}
				roll -= weight;
			}
		}
		else
		{
			if (cardIds.Length < 1)
			{
				throw new InvalidDataException("Enchantment bead has no monster card definition");
			}
			JsonElement picked = cardIds.Length == 1 ? cardIds[0] : cardIds[Random.Shared.Next(cardIds.Length)];
			if (picked.ValueKind != JsonValueKind.Number || !picked.TryGetUInt32(out selectedCardId) || selectedCardId == 0)
			{
				throw new InvalidDataException("Enchantment bead has invalid monster card id");
			}
		}
		PvfContentRecord cardRecord = stackables.FindStackable(selectedCardId) ?? throw new InvalidDataException("Missing enchantment card");
		PvfEnchantmentRules.Card card = PvfEnchantmentRules.ReadCard(cardRecord);
		PvfContentRecord target = equipment.FindEquipment(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Target is not equipment");
		PvfEquipmentRules.Rule? targetRule = PvfEquipmentRules.Read(target);
		if (targetRule?.Type == "[creature]" && Inventory?.Creatures != null && !Inventory.Creatures.Hatched(inventoryItemRecord2.Item))
		{
			throw new InvalidDataException("Unhatched creature egg cannot be enchanted");
		}
		if (!PvfEnchantmentRules.Allows(pvfContentRecord, card, target, cardRecord, character, Inventory?.JobToken(character)))
		{
			throw new InvalidDataException("Enchantment target restriction");
		}
		byte tier = inventoryItemRecord.State[18];
		if (!card.Tiers.Any((PvfEnchantmentRules.Tier t) => t.Index == tier))
		{
			throw new InvalidDataException("Unknown source enchantment tier");
		}
		EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(inventoryItemRecord2.State) with
		{
			Card = card.Item,
			CardLevel = tier
		};
		byte[] nextState = EquipmentEnhancementCn115.Apply(inventoryItemRecord2.State, state);
		if (targetRule?.Type == "[title name]")
		{
			nextState.AsSpan(97, 4).Clear();
		}
		return CommitState(character, key, identity, inventoryItemRecord2, nextState, inventoryItemRecord, 1u, EquipmentEnhancementCn115.EnchantSuccess(enchantRequest, trailer));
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
		if (inventoryItemRecord.Item != investRequest.SourceItem || inventoryItemRecord2.Item != investRequest.TargetItem || inventoryItemRecord.Instance == inventoryItemRecord2.Instance)
		{
			throw new InvalidDataException("Enhancement item identity changed");
		}
		if (inventoryItemRecord2.State[13] != 0
			|| inventoryItemRecord2.State[109] != 0
			|| Cn110InventorySortLocks.Locked(inventoryItemRecord2.State)
			|| Cn115ItemExpiration.IsExpired(inventoryItemRecord2.State, null, DateTimeOffset.UtcNow, options?.LocalPermanentItems ?? false))
		{
			throw new InvalidDataException("Target equipment is sealed, locked or expired");
		}
		TrainingRestrictions?.RequireUpgradeAllowed(character, inventoryItemRecord2, true);
		PvfContentRecord source = RequireConsumable(inventoryItemRecord);
		PvfConsumableRules.Rule rule = PvfConsumableRules.Read(source, options?.LocalPermanentItems ?? false);
		if (character.Level < rule.MinimumLevel || (rule.Jobs.Length != 0 && !rule.Jobs.Contains("[all]") && Inventory != null && !rule.Jobs.Contains(Inventory.JobToken(character))))
		{
			throw new InvalidDataException("Character does not meet amplification book requirements");
		}
		PvfAmplificationCatalog.Book book = amplification.Find(inventoryItemRecord.Item) ?? throw new InvalidDataException($"Item {inventoryItemRecord.Item} is not registered as an amplification book");
		if (book.Kind == "[multi item random invest upgrade option]")
		{
			throw new InvalidDataException("Batch random amplification has no decoded request layout yet");
		}
		PvfContentRecord script = equipment.FindEquipment(inventoryItemRecord2.Item) ?? throw new InvalidDataException("Target is not equipment");
		if (PvfUpgradeTicket.Values(script, "[impossible contents]").Any((JsonElement v) => v.ValueKind == JsonValueKind.String && v.GetString() is "amplify upgrade" or "amplify" or "amplification" or "invest option"))
		{
			throw new InvalidDataException("Target equipment forbids amplification");
		}
		JsonElement[] usableLevels = PvfEnchantmentRules.Values(source.Sections, "[check usable itemlevel]");
		if (usableLevels.Length == 2 && usableLevels[0].ValueKind == JsonValueKind.Number && usableLevels[0].TryGetInt32(out int minUsableLevel) && usableLevels[1].ValueKind == JsonValueKind.Number && usableLevels[1].TryGetInt32(out int maxUsableLevel))
		{
			int targetLevel = PvfEquipmentRules.Read(script)?.MinimumLevel ?? 0;
			if (targetLevel < minUsableLevel || targetLevel > maxUsableLevel)
			{
				throw new InvalidDataException("Target equipment level is outside book limits");
			}
		}
		string rarity = amplification.RequireAmplifiable(script, investRequest.Option);
		if (book.Option != "[all]" && book.Option != amplification.Option(investRequest.Option))
		{
			throw new InvalidDataException("Book does not allow selected attribute");
		}
		EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(inventoryItemRecord2.State);
		if (state.AmplifyType > 4)
		{
			throw new InvalidDataException("Unpurified equipment must be purified first");
		}
		bool flag = book.Kind == "[random invest upgrade option]";
		if (book.Kind == PvfAmplificationCatalog.Reinvest)
		{
			if (state.AmplifyType is < 1 or > 4 || state.AmplifyValue == 0)
			{
				throw new InvalidDataException("Reinvest book requires already-amplified equipment");
			}
			if (book.Limit is > 0 && state.Reinforcement > book.Limit.Value)
			{
				throw new InvalidDataException("Equipment amplification level exceeds book limit");
			}
		}
		else if (flag)
		{
			if (state.AmplifyType is >= 1 and <= 4 && state.AmplifyType == investRequest.Option)
			{
				throw new InvalidDataException("Random amplification book cannot reassign the attribute the equipment already has");
			}
		}
		else if (state.Reinforcement != 0 || state.AmplifyType != 0 || state.AmplifyValue != 0)
		{
			throw new InvalidDataException("Equipment already has a reinforcement or amplification level");
		}
		if (book.Kind == PvfAmplificationCatalog.Reinvest && state.AmplifyType == investRequest.Option)
		{
			throw new InvalidDataException("This book cannot reassign the attribute the equipment already has");
		}
		byte reinforcement = state.Reinforcement;
		if (flag)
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
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
		if (num < book.Count)
		{
			throw new InvalidDataException("Insufficient books");
		}
		byte[] nextState = EquipmentEnhancementCn115.Apply(inventoryItemRecord2.State, state);
		nextState.AsSpan(175, 10).Clear();
		InventoryUseCooldown? cooldown = null;
		if (rule.CooldownMilliseconds > 0)
		{
			long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
			string cooldownKey = rule.CooldownGroup.HasValue ? $"group:{rule.CooldownGroup.Value}" : $"item:{inventoryItemRecord.Item}";
			cooldown = new InventoryUseCooldown(cooldownKey, nowMs, checked(nowMs + rule.CooldownMilliseconds));
		}
		return CommitState(character, key, identity, inventoryItemRecord2, nextState, inventoryItemRecord, book.Count, EquipmentEnhancementCn115.InvestSuccess(investRequest, num - book.Count, state, trailer), cooldown);
	}

	private InventoryUseResult CommitState(CharacterRecord character, string key, byte[] identity, InventoryItemRecord target, byte[] nextState, InventoryItemRecord source, uint count, byte[] response, InventoryUseCooldown? cooldown = null)
	{
		return store.EnhanceOnce(character.AccountId, character.Id, key, identity, target, nextState, new _003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(source, count)), checked((uint)store.Gold(character.AccountId, character.Id)), 0u, Array.Empty<EquipmentSharedConsumption>(), response, cooldown: cooldown) ?? throw new InvalidDataException("Equipment or material changed before enhancement commit");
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
		PvfContentRecord? pvfContentRecord = stackables.FindStackable(item.Item) ?? throw new InvalidDataException("Source is not a consumable");
		PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
		if (BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)) == 0 || Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, options?.LocalPermanentItems ?? false))
		{
			throw new InvalidDataException("Enhancement consumable is empty or expired");
		}
		return pvfContentRecord;
	}
}
