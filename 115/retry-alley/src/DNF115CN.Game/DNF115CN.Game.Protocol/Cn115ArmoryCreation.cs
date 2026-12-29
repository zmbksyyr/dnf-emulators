using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ArmoryCreation(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options)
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
			PvfEquipment115.Material[]? obj = PvfEquipmentArmory.Default.CreationCost(choice.Item, request.MaterialGroup) ?? throw new InvalidDataException("No PVF journal creation recipe for item and payment group");
			uint valueOrDefault = dictionary.GetValueOrDefault(choice.Item);
			if (valueOrDefault == 0)
			{
				throw new InvalidDataException("Creation requires equipment in the character armory");
			}
			list.Add(new ArmoryChange(choice.Item, valueOrDefault, -1, PvfEquipmentArmory.Default.Maximum(inventory.Equipment(choice.Item)), 1u));
			PvfEquipment115.Material[] array = obj;
			foreach (PvfEquipment115.Material material in array)
			{
				dictionary2[material.Item] = checked(dictionary2.GetValueOrDefault(material.Item) + material.Count);
			}
		}
		IReadOnlyDictionary<uint, uint> dictionary3 = store.SharedMaterials(character.AccountId);
		IReadOnlyList<InventoryItemRecord> readOnlyList = store.ListWithAccountCommonItems(character.AccountId, character.Id);
		List<EquipmentMaterialConsumption> list2 = new List<EquipmentMaterialConsumption>();
		List<EquipmentSharedConsumption> list3 = new List<EquipmentSharedConsumption>();
		Cn115EquipmentGold.Plan plan = Cn115EquipmentGold.Quote(store, character, dictionary2.GetValueOrDefault(0u), options.ArmoryUseAccountVaultGold);
		foreach (KeyValuePair<uint, uint> item2 in dictionary2.Where((KeyValuePair<uint, uint> c) => c.Key != 0 && c.Value != 0))
		{
			var (item, num5) = item2;
			if (SqliteAccountMaterialStore.Contains(item))
			{
				uint valueOrDefault2 = dictionary3.GetValueOrDefault(item);
				if (valueOrDefault2 < num5)
				{
					throw new InvalidDataException("Insufficient shared creation material");
				}
				list3.Add(new EquipmentSharedConsumption(item, valueOrDefault2, num5));
				continue;
			}
			PvfContentRecord source = delivery.Stackable(item) ?? throw new InvalidDataException("Missing creation material definition");
			PvfStackableInventoryRules.Rule rule2 = PvfStackableInventoryRules.Read(source);
			uint num6 = num5;
			foreach (InventoryItemRecord item3 in from i in readOnlyList
				where i.Item == item && Cn115MaterialInventory.CanConsume(i, rule2)
				orderby i.Address.Slot
				select i)
			{
				if (item3.State.Length != 212 || item3.Sockets.Length != 0 || item3.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(item3.State.AsSpan(2)) != item || Cn115ItemExpiration.IsExpired(item3.State, rule2.ExpirationLocal, DateTimeOffset.UtcNow, options.LocalPermanentItems))
				{
					continue;
				}
				uint num7 = Math.Min(num6, BinaryPrimitives.ReadUInt32LittleEndian(item3.State.AsSpan(6)));
				if (num7 != 0)
				{
					list2.Add(new EquipmentMaterialConsumption(item3, num7));
					num6 -= num7;
					if (num6 == 0)
					{
						break;
					}
				}
			}
			if (num6 == 0)
			{
				continue;
			}
			throw new InvalidDataException("Insufficient bag creation material");
		}
		Cn115StackGrantPlanner.Plan plan2 = delivery.Plan(readOnlyList, request.Items.Select((EquipmentArmoryCreateCn115.Choice i) => (Item: i.Item, 1u)).ToArray()) ?? throw new InvalidDataException("Created equipment does not fit the bag");
		if (plan2.Updates.Length != 0)
		{
			throw new InvalidDataException("Equipment creation cannot stack");
		}
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		uint walletBefore = plan.WalletBefore;
		uint walletCost = plan.WalletCost;
		byte[] response = EquipmentArmoryCreateCn115.Result(success: true, 0);
		IReadOnlyList<CashShopDelivery> newItems = plan2.NewItems;
		IReadOnlyList<ArmoryChange> armory = list;
		EquipmentAccountGoldConsumption accountGold = plan.AccountGold;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, list2, walletBefore, walletCost, list3, response, null, null, newItems, null, armory, null, null, null, null, null, accountGold) ?? throw new InvalidDataException("Creation materials or inventory changed before commit");
	}
}
