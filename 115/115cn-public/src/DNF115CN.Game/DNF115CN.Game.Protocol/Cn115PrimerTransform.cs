using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115PrimerTransform(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options)
{
	public InventoryUseResult Transform(CharacterRecord character, string key, byte[] identity)
	{
		PrimerTransformCn115.Request request = PrimerTransformCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (character.Level < 115 || request.SingleWindow > 1)
		{
			throw new InvalidDataException("Invalid oath exchange character/window");
		}
		inventory.Armory.Initialize(character);
		PvfEquipmentArmory catalog = PvfEquipmentArmory.Default;
		Dictionary<uint, uint> stock = store.Armory(character.AccountId, character.Id).ToDictionary((ArmoryItemRecord r) => r.Item, (ArmoryItemRecord r) => r.Quantity);
		IReadOnlyList<InventoryItemRecord> readOnlyList = store.List(character.AccountId, character.Id);
		Dictionary<ItemAddress, InventoryItemRecord> dictionary = readOnlyList.ToDictionary((InventoryItemRecord r) => r.Address);
		HashSet<long> claimed = new HashSet<long>();
		Dictionary<uint, uint> dictionary2 = new Dictionary<uint, uint>();
		Dictionary<uint, long> dictionary3 = new Dictionary<uint, long>();
		List<EquipmentRelocation> list = new List<EquipmentRelocation>();
		List<CashShopDelivery> list2 = new List<CashShopDelivery>();
		HashSet<ItemAddress> reserved = readOnlyList.Select((InventoryItemRecord i) => i.Address).ToHashSet();
		foreach (var item3 in new (short, PrimerTransformCn115.Entry)[1] { (49, request.Oath) }.Concat(request.Crystals.Select((PrimerTransformCn115.Entry item3, int index) => (Slot: PrimerTransformCn115.CrystalSlot(index), Entry: item3))).Where(((short Slot, PrimerTransformCn115.Entry Entry) r) => !r.Entry.Empty))
		{
			short item = item3.Item1;
			PrimerTransformCn115.Entry entry = item3.Item2;
			PvfContentRecord item2 = inventory.Equipment(entry.Item) ?? throw new InvalidDataException("Missing oath/crystal definition");
			PvfEquipmentRules.Rule rule = inventory.Rule(entry.Item) ?? throw new InvalidDataException("Invalid oath/crystal rules");
			if (rule.Type != ((item == 49) ? "[oath]" : "[primer]") || rule.MinimumLevel != 115 || !catalog.Contains(entry.Item))
			{
				throw new InvalidDataException("Item does not match the current oath/crystal row");
			}
			if (!Cn115EquipmentSlots.PrimerFits(item, rule.Type, PvfNpcShopCatalog.Scalar(item2, "[rarity]")))
			{
				throw new InvalidDataException("Crystal rarity does not fit the current CN slot");
			}
			ItemAddress itemAddress = new ItemAddress(3, item);
			InventoryItemRecord valueOrDefault = dictionary.GetValueOrDefault(itemAddress);
			if (valueOrDefault?.Item == entry.Item)
			{
				continue;
			}
			PvfEquipment115.Material[]? array = catalog.TransformCost(item2, request.MaterialGroup) ?? throw new InvalidDataException("No current PVF oath/crystal payment group");
			byte[] state = inventory.NewItemState(entry.Item, 999999995u);
			if (!Eligible(character, rule))
			{
				throw new InvalidDataException("Character cannot equip the selected oath/crystal");
			}
			if (stock.GetValueOrDefault(entry.Item) > dictionary2.GetValueOrDefault(entry.Item))
			{
				dictionary2[entry.Item] = checked(dictionary2.GetValueOrDefault(entry.Item) + 1);
				if ((object)valueOrDefault != null)
				{
					ItemAddress itemAddress2 = (from s in Enumerable.Range(9, options.EquipmentBagLastSlot - 8)
						select new ItemAddress(0, (short)s)).FirstOrDefault((ItemAddress a) => !reserved.Contains(a), new ItemAddress(byte.MaxValue, 0));
					if (itemAddress2.Space == byte.MaxValue)
					{
						throw new InvalidDataException("No room to preserve the previous oath/crystal");
					}
					if (!claimed.Add(valueOrDefault.Instance))
					{
						throw new InvalidDataException("Oath source used by multiple rows");
					}
					reserved.Add(itemAddress2);
					list.Add(new EquipmentRelocation(valueOrDefault, itemAddress2));
				}
				list2.Add(new CashShopDelivery(entry.Item, itemAddress, state, Array.Empty<byte>(), Array.Empty<byte>()));
			}
			else
			{
				InventoryItemRecord inventoryItemRecord = (from i in readOnlyList
					where i.Item == entry.Item && i.Address.Space == 0 && i.Address.Slot >= 9 && i.Address.Slot <= options.EquipmentBagLastSlot && !claimed.Contains(i.Instance)
					orderby (!(i.Address == new ItemAddress(entry.Space, entry.Slot))) ? 1 : 0, i.Address.Slot
					select i).FirstOrDefault() ?? throw new InvalidDataException("No owned oath/crystal source");
				if (!inventory.CanPlace(character, inventoryItemRecord, inventoryItemRecord.Address))
				{
					throw new InvalidDataException("Invalid oath/crystal source instance");
				}
				claimed.Add(inventoryItemRecord.Instance);
				list.Add(new EquipmentRelocation(inventoryItemRecord, itemAddress));
				if ((object)valueOrDefault != null)
				{
					if (!claimed.Add(valueOrDefault.Instance))
					{
						throw new InvalidDataException("Oath source used by multiple rows");
					}
					list.Add(new EquipmentRelocation(valueOrDefault, inventoryItemRecord.Address));
				}
			}
			PvfEquipment115.Material[] array2 = array;
			foreach (PvfEquipment115.Material material in array2)
			{
				dictionary3[material.Item] = checked(dictionary3.GetValueOrDefault(material.Item) + material.Count);
			}
		}
		byte[] response = PrimerTransformCn115.Result(success: true, 0, request, options.ArmoryTransformResultValue);
		if (list.Count == 0 && list2.Count == 0)
		{
			return new InventoryUseResult(Replayed: false, response);
		}
		Cn115EquipmentCosts.Plan plan = new Cn115EquipmentCosts(store, delivery, options).Quote(character, readOnlyList, dictionary3, options.ArmoryUseAccountVaultGold);
		if (plan.Credits.Length != 0)
		{
			throw new InvalidDataException("Unexpected oath exchange credit");
		}
		ArmoryChange[] array3 = dictionary2.Select((KeyValuePair<uint, uint> r) => new ArmoryChange(r.Key, stock[r.Key], -checked((int)r.Value), catalog.Maximum(inventory.Equipment(r.Key)), r.Value)).ToArray();
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		EquipmentMaterialConsumption[] materials = plan.Materials;
		uint gold = plan.Gold;
		uint goldCost = plan.GoldCost;
		EquipmentSharedConsumption[] shared = plan.Shared;
		IReadOnlyList<CashShopDelivery> deliveries = list2;
		IReadOnlyList<ArmoryChange> armory = array3;
		IReadOnlyList<EquipmentRelocation> relocations = list;
		EquipmentAccountGoldConsumption accountGold = plan.AccountGold;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, materials, gold, goldCost, shared, response, null, null, deliveries, null, armory, null, null, null, relocations, null, accountGold) ?? throw new InvalidDataException("Oath/crystal ownership or payment changed");
	}

	private bool Eligible(CharacterRecord character, PvfEquipmentRules.Rule rule)
	{
		string text = inventory.JobToken(character);
		if (text != null)
		{
			return PvfEquipmentRules.MeetsBaseRequirements(rule, character.Level, text, rule.Type);
		}
		return false;
	}
}
