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
		EquipmentEnhancementCn115.State state = EquipmentEnhancementCn115.Read(inventoryItemRecord2.State) with
		{
			Card = card.Item,
			CardLevel = tier
		};
		return Commit(character, key, identity, inventoryItemRecord2, inventoryItemRecord, 1u, state, EquipmentEnhancementCn115.EnchantSuccess(enchantRequest, trailer));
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
		bool flag = book.Kind == "[random invest upgrade option]";
		if (!flag && state.Reinforcement != 0)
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
		return Commit(character, key, identity, inventoryItemRecord2, inventoryItemRecord, book.Count, state, EquipmentEnhancementCn115.InvestSuccess(investRequest, num - book.Count, state, trailer));
	}

	private InventoryUseResult Commit(CharacterRecord character, string key, byte[] identity, InventoryItemRecord target, InventoryItemRecord source, uint count, EquipmentEnhancementCn115.State state, byte[] response)
	{
		return store.EnhanceOnce(character.AccountId, character.Id, key, identity, target, EquipmentEnhancementCn115.Apply(target.State, state), new _003C_003Ez__ReadOnlySingleElementList<EquipmentMaterialConsumption>(new EquipmentMaterialConsumption(source, count)), checked((uint)store.Gold(character.AccountId, character.Id)), 0u, Array.Empty<EquipmentSharedConsumption>(), response) ?? throw new InvalidDataException("Equipment or material changed before enhancement commit");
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
