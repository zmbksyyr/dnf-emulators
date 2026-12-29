using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ArmoryCreation(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, Cn115Storage? storage = null)
{
	public InventoryUseResult Create(CharacterRecord character, string key, byte[] identity)
	{
		EquipmentArmoryCreateCn115.Request request = EquipmentArmoryCreateCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		inventory.Armory.Initialize(character);
		Dictionary<uint, uint> dictionary = store.Armory(character.AccountId, character.Id).ToDictionary((ArmoryItemRecord i) => i.Item, (ArmoryItemRecord i) => i.Quantity);
		List<ArmoryChange> list = new List<ArmoryChange>();
		Dictionary<uint, uint> dictionary2 = new Dictionary<uint, uint>();
		EquipmentArmoryCreateCn115.Choice[] items = request.Items;
		foreach (EquipmentArmoryCreateCn115.Choice choice in items)
		{
			PvfEquipmentRules.Rule rule = inventory.Rule(choice.Item);
			if ((object)rule == null || rule.Type != Cn115EquipmentSlots.Type(choice.EquipmentSlot, rule.Type))
			{
				throw new InvalidDataException("Creation item does not match its equipment slot");
			}
			PvfEquipment115.Material[]? array = inventory.Armory.Catalog.CreationCost(choice.Item, request.MaterialGroup) ?? throw new InvalidDataException("No PVF journal creation recipe for item and payment group");
			uint valueOrDefault = dictionary.GetValueOrDefault(choice.Item);
			if (valueOrDefault == 0)
			{
				throw new InvalidDataException("Creation requires equipment in the character armory");
			}
			list.Add(new ArmoryChange(choice.Item, valueOrDefault, -1, inventory.Armory.Catalog.Maximum(inventory.Equipment(choice.Item)), 1u));
			PvfEquipment115.Material[] array2 = array;
			foreach (PvfEquipment115.Material material in array2)
			{
				dictionary2[material.Item] = checked(dictionary2.GetValueOrDefault(material.Item) + material.Count);
			}
		}
        IReadOnlyList<InventoryItemRecord> readOnlyList = store.ListWithAccountCommonItems(character.AccountId, character.Id);
        var payment = new Cn110ArmoryCosts(store, delivery, options, options.ArmoryUseVaultMaterials ? storage : null).Quote(character, readOnlyList,
            dictionary2.ToDictionary(c => c.Key, c => (long)c.Value));
        var plan = payment.Bag;
        var list2 = plan.Materials;
        var list3 = plan.Shared;
		Cn115StackGrantPlanner.Plan plan2 = delivery.Plan(Cn110ArmoryCosts.AfterPayment(readOnlyList, list2), request.Items.Select((EquipmentArmoryCreateCn115.Choice i) => (Item: i.Item, 1u)).ToArray()) ?? throw new InvalidDataException("Created equipment does not fit the bag");
		if (plan2.Updates.Length != 0)
		{
			throw new InvalidDataException("Equipment creation cannot stack");
		}
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		uint walletBefore = plan.Gold;
		uint walletCost = plan.GoldCost;
		byte[] response = EquipmentArmoryCreateCn115.Result(success: true, 0);
		IReadOnlyList<CashShopDelivery> newItems = plan2.NewItems.Select(i => i with { State = Cn110EquipmentWave2.MarkArmory(i.State) }).ToArray();
		IReadOnlyList<ArmoryChange> armory = list;
		EquipmentAccountGoldConsumption accountGold = plan.AccountGold;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, list2, walletBefore, walletCost, list3, response, null, null, newItems, null, armory, null, null, null, null, null, accountGold, vaultMaterials: payment.Vault, vaultInitialCapacity: options.SelectionStorageCapacity) ?? throw new InvalidDataException("Creation materials or inventory changed before commit");
	}
}
