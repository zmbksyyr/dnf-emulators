using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115ArmoryTransform(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, Cn115Storage? storage = null)
{
	public Cn115BoostUpTraining? Training { get; set; }

	public InventoryUseResult Transform(CharacterRecord character, string key, byte[] identity)
	{
		EquipmentArmoryTransformCn115.Request request = EquipmentArmoryTransformCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		inventory.Armory.Initialize(character);
		PvfEquipmentArmory catalog = inventory.Armory.Catalog;
		Dictionary<uint, uint> available = store.Armory(character.AccountId, character.Id).ToDictionary((ArmoryItemRecord i) => i.Item, (ArmoryItemRecord i) => i.Quantity);
		IReadOnlyList<InventoryItemRecord> readOnlyList = store.List(character.AccountId, character.Id);
		if (request.Items.Any(c => Cn115HolyEquipmentCatalog.IsBaseItem(c.Item)))
			return SwitchHoly(character, key, identity, request, readOnlyList, available);
		List<EquipmentReplacement> list = new List<EquipmentReplacement>();
		List<(uint, uint)> list2 = new List<(uint, uint)>();
		Dictionary<uint, long> costs = new Dictionary<uint, long>();
		Dictionary<uint, int> deltas = new Dictionary<uint, int>();
		Dictionary<uint, uint> required = new Dictionary<uint, uint>();
		BoostUpTrainingState boostUpTrainingState = Training?.State(character);
		BoostUpTrainingState training = (((object)boostUpTrainingState != null && boostUpTrainingState.Step == 10 && boostUpTrainingState.Guide == 2) ? boostUpTrainingState : null);
		bool flag = false;
		EquipmentArmoryTransformCn115.Choice[] items = request.Items;
		foreach (EquipmentArmoryTransformCn115.Choice choice in items)
		{
			PvfContentRecord pvfContentRecord = inventory.Equipment(choice.Item) ?? throw new InvalidDataException("Unknown transform equipment");
			PvfEquipmentRules.Rule rule = inventory.Rule(choice.Item);
			if ((object)rule == null || rule.MinimumLevel != 115 || rule.Type != Cn115EquipmentSlots.Type(choice.EquipmentSlot, rule.Type))
			{
				throw new InvalidDataException("Transform equipment does not match the requested slot");
			}
			bool ascended = catalog.IsAscended(pvfContentRecord);
			if (ascended && (character.Level < 115 || choice.Space == 36))
				throw new InvalidDataException("Ascended armor requires a level 115 character and a source instance");
			uint debit = choice.Item;
			PvfEquipment115.Material[] array = catalog.TransformCost(pvfContentRecord, request.MaterialGroup) ?? throw new InvalidDataException("No current PVF transform recipe");
			uint num2;
			InventoryItemRecord inventoryItemRecord;
			PvfContentRecord pvfContentRecord2;
			bool flag2;
			PvfBoostUpTrainingModeCatalog.CostDiscount costDiscount;
			int num4;
			PvfEquipment115.Material[] array2;
			checked
			{
				num2 = ((choice.Space != 36) ? 1u : ((uint)request.Count));
				if (num2 > catalog.TransformMaximum(pvfContentRecord))
				{
					throw new InvalidDataException("Invalid equipment transform quantity");
				}
				if (choice.Space == 36)
				{
					int index = unchecked(choice.Slot - 363);
					if (index < 0 || index >= SqliteAccountMaterialStore.ItemIds.Count || !array.Any((PvfEquipment115.Material c) => c.Item == SqliteAccountMaterialStore.ItemIds[index] && c.Count != 0))
					{
						throw new InvalidDataException("Transform source is not the required shared material");
					}
					array2 = array;
					foreach (PvfEquipment115.Material material in array2)
					{
						Cost(material.Item, unchecked((long)material.Count) * unchecked((long)num2));
					}
					list2.Add((choice.Item, num2));
					goto IL_076c;
				}
				inventoryItemRecord = readOnlyList.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(choice.Space, choice.Slot)) ?? throw new InvalidDataException("Transform source is not owned");
				pvfContentRecord2 = inventory.Equipment(inventoryItemRecord.Item) ?? throw new InvalidDataException("Missing transform source definition");
				PvfEquipmentRules.Rule rule2 = inventory.Rule(inventoryItemRecord.Item);
				if ((object)rule2 == null || rule2.MinimumLevel != 115 || rule2.Type != rule.Type ||
					Cn115HolyEquipmentCatalog.IsBaseItem(inventoryItemRecord.Item) || ascended != catalog.IsAscended(pvfContentRecord2) ||
					(!ascended && !catalog.Contains(inventoryItemRecord.Item)) ||
					(choice.Space == 3 && choice.Slot != choice.EquipmentSlot) || (choice.Space == 0 && choice.Slot < 9))
				{
					throw new InvalidDataException("Invalid transform source or armor stage");
				}
				CheckSource(inventoryItemRecord, pvfContentRecord2, ascended);
				if (inventoryItemRecord.Item == choice.Item)
				{
					continue;
				}
				if (ascended)
					debit = AscendedStock(pvfContentRecord, rule.Type, available);
				flag2 = PvfEquipmentArmory.Rarity(pvfContentRecord2) == PvfEquipmentArmory.Rarity(pvfContentRecord);
				costDiscount = (((object)training == null) ? null : Training.Catalog.Discounts.SingleOrDefault((PvfBoostUpTrainingModeCatalog.CostDiscount d) => d.Step == training.Step && d.State == training.Guide && d.Condition == 0));
				if ((object)costDiscount != null && choice.Space == 3)
				{
					PvfBoostUpTrainingEquipmentGroups? groups = Training.Groups;
					if (groups != null && groups.Contains(Training.Catalog.Find(10).Mission.Groups, choice.Item))
					{
						PvfBoostUpTrainingItemRestrictions.Rule rule3 = Training.Restrictions?.Read(inventoryItemRecord);
						num4 = (((object)rule3 != null && rule3.Group == 207) ? 1 : 0);
						goto IL_056d;
					}
				}
				num4 = 0;
				goto IL_056d;
			}
			IL_076c:
			required[debit] = checked(required.GetValueOrDefault(debit) + num2);
			Change(debit, -checked((int)num2));
			continue;
			IL_056d:
			bool flag3 = (byte)num4 != 0;
			flag |= flag3;
			bool journalOnly = (inventoryItemRecord.State[123] & 0x10) != 0 || Training?.Restrictions?.JournalOnly(inventoryItemRecord) == true;
			array2 = array;
			foreach (PvfEquipment115.Material material2 in array2)
			{
				if (!flag2 || !SqliteAccountMaterialStore.Contains(material2.Item))
				{
					Cost(material2.Item, flag3 ? (checked(material2.Count * (100 - ((material2.Item == 0) ? costDiscount.Gold : costDiscount.Material))) / 100) : material2.Count);
				}
			}
			if (!flag2 && !journalOnly)
			{
				array2 = catalog.TransformRefund(pvfContentRecord2) ?? throw new InvalidDataException("Source rarity refund mode still needs current-client evidence");
				foreach (PvfEquipment115.Material material3 in array2)
				{
					Cost(material3.Item, 0L - (long)material3.Count);
				}
				byte b = EquipmentAwakeningCn115.Level(inventoryItemRecord.State);
				if (b > 0)
				{
					PvfEquipment115.AwakeningQuote awakeningQuote = PvfEquipment115.Default.Quote(inventoryItemRecord.Item, b, request.MaterialGroup)
						?? PvfEquipment115.Default.Quote(inventoryItemRecord.Item, b, 1)
						?? PvfEquipment115.Default.Quote(inventoryItemRecord.Item, b, 0)
						?? throw new InvalidDataException("Missing awakening refund rule");
					array2 = awakeningQuote.Refund;
					foreach (PvfEquipment115.Material material4 in array2)
					{
						Cost(material4.Item, 0L - (long)material4.Count);
					}
				}
			}
			byte[] array3 = inventoryItemRecord.State.ToArray();
			BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(2), choice.Item);
			if (!flag2)
			{
				array3 = EquipmentAwakeningCn115.Apply(array3, 0, choice.Item, upgrade: true);
			}
			if (journalOnly)
			{
				array3[123] |= 16;
			}
			if (choice.Space == 3 && !inventory.CanPlace(character, inventoryItemRecord with
			{
				Item = choice.Item,
				State = array3
			}, inventoryItemRecord.Address))
			{
				throw new InvalidDataException("Character cannot wear the transformed equipment");
			}
			list.Add(new EquipmentReplacement(inventoryItemRecord, Cn110EquipmentWave2.MarkArmory(array3)));
			if (!journalOnly)
			{
				Change(inventoryItemRecord.Item, 1);
			}
			goto IL_076c;
		}
		if (list.Count == 0 && list2.Count == 0)
		{
			return new InventoryUseResult(Replayed: false, EquipmentArmoryTransformCn115.Result(success: true, 0, request, options.ArmoryTransformResultValue));
		}
		if (required.Any((KeyValuePair<uint, uint> r) => available.GetValueOrDefault(r.Key) < r.Value))
		{
			throw new InvalidDataException("Not enough equipment in the character armory");
		}
		ArmoryChange[] array4 = deltas.Select((KeyValuePair<uint, int> r) => new ArmoryChange(r.Key, available.GetValueOrDefault(r.Key), r.Value, catalog.TransformMaximum(inventory.Equipment(r.Key)), required.GetValueOrDefault(r.Key))).ToArray();
		var payment = new Cn110ArmoryCosts(store, delivery, options, options.ArmoryUseVaultMaterials ? storage : null).Quote(character, readOnlyList, costs);
        Cn115EquipmentCosts.Plan plan = payment.Bag;
		Cn115ShopInventory cn115ShopInventory = delivery;
		(uint, uint)[] credits = plan.Credits;
		int num = 0;
		(uint, uint)[] array5 = new (uint, uint)[list2.Count + credits.Length];
		Span<(uint, uint)> span = CollectionsMarshal.AsSpan(list2);
		span.CopyTo(new Span<(uint, uint)>(array5).Slice(num, span.Length));
		num += span.Length;
		ReadOnlySpan<(uint, uint)> readOnlySpan = new ReadOnlySpan<(uint, uint)>(credits);
		readOnlySpan.CopyTo(new Span<(uint, uint)>(array5).Slice(num, readOnlySpan.Length));
		num += readOnlySpan.Length;
		Cn115StackGrantPlanner.Plan plan2 = cn115ShopInventory.Plan(Cn110ArmoryCosts.AfterPayment(readOnlyList, plan.Materials), new _003C_003Ez__ReadOnlyArray<(uint, uint)>(array5)) ?? throw new InvalidDataException("Transform results do not fit the inventory");
		list.AddRange(plan2.Updates.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After)));
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		EquipmentMaterialConsumption[] materials = plan.Materials;
		uint gold = plan.Gold;
		uint goldCost = plan.GoldCost;
		EquipmentSharedConsumption[] shared = plan.Shared;
		byte[] response = EquipmentArmoryTransformCn115.Result(success: true, 0, request, options.ArmoryTransformResultValue);
		var createdEquipment = list2.Select(i => i.Item1).ToHashSet();
        IReadOnlyList<CashShopDelivery> newItems = plan2.NewItems.Select(i => createdEquipment.Contains(i.Item)
            ? i with { State = Cn110EquipmentWave2.MarkArmory(i.State) } : i).ToArray();
		IReadOnlyList<EquipmentReplacement> replacements = list;
		IReadOnlyList<ArmoryChange> armory = array4;
		EquipmentAccountGoldConsumption accountGold = plan.AccountGold;
		BoostUpTrainingState trainingMission = (flag ? training : null);
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, materials, gold, goldCost, shared, response, null, null, newItems, replacements, armory, null, null, null, null, null, accountGold, returnDestroyedFusion: false, null, null, trainingMission, vaultMaterials: payment.Vault, vaultInitialCapacity: options.SelectionStorageCapacity) ?? throw new InvalidDataException("Transform inventory or materials changed before commit");
		void Change(uint item, int delta)
		{
			deltas[item] = checked(deltas.GetValueOrDefault(item) + delta);
		}
		void Cost(uint item, long count)
		{
			costs[item] = checked(costs.GetValueOrDefault(item) + count);
		}
	}
}
