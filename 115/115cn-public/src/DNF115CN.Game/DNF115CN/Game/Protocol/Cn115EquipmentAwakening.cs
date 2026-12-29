using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentAwakening(SqliteInventoryStore store, SqliteAccountMaterialStore shared, PvfContentStore equipment, PvfContentStore stackables, Cn115BootstrapOptions options)
{
    public PvfEquipment115? Catalog { private get; init; }
	public Cn110EquipmentBulkPayments? BulkPayments { get; init; }
	public Cn115Inventory? Inventory { get; init; }
	public InventoryUseResult Awaken(CharacterRecord character, string key, byte[] identity)
	{
		EquipmentAwakeningCn115.Request request = EquipmentAwakeningCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		if (request.Action != 0 && !(request.Action == 1 && BulkPayments != null))
		{
			throw new InvalidDataException("Equipment awakening reset/refund is not connected yet");
		}
		byte space = request.Space;
		bool flag = ((space == 0 || space == 3) ? true : false);
		if (!flag || request.Slot < 0 || (space == 0 && request.Slot < 9))
		{
			throw new InvalidDataException("Invalid equipment awakening address");
		}
		IReadOnlyDictionary<uint, uint> dictionary = shared.List(character.AccountId);
		IReadOnlyList<InventoryItemRecord> source = store.ListWithAccountCommonItems(character.AccountId, character.Id);
		InventoryItemRecord inventoryItemRecord = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.Space, request.Slot)) ?? throw new InvalidDataException("Missing owned awakening equipment");
		byte b = EquipmentAwakeningCn115.Level(inventoryItemRecord.State);
		// Native FUN_144b67620 / sub_144b6ee80 allow journal-only (State[123] & 0x10) and
		// sort-locked (State[96] != 0) equipment in-place; retain seal, security lock, and expiry guards.
		if (BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item
			|| (object)equipment.FindEquipment(inventoryItemRecord.Item) == null
			|| inventoryItemRecord.State[13] != 0
			|| inventoryItemRecord.State[109] != 0
			|| Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, null, DateTimeOffset.UtcNow, options.LocalPermanentItems))
		{
			throw new InvalidDataException("Invalid, locked, sealed or expired awakening equipment");
		}
		if (request.Action == 1 && BulkPayments is { } refunds)
            return refunds.ResetAwakening(character, key, identity, request, inventoryItemRecord, source, Catalog);
        PvfEquipment115.AwakeningQuote awakeningQuote = (Catalog ?? PvfEquipment115.Default).Quote(inventoryItemRecord.Item, b, request.MaterialGroup) ?? throw new InvalidDataException("Equipment or material group has no awakening rule");
		bool flag2 = b == awakeningQuote.Maximum;
		if (flag2 ? (!awakeningQuote.Upgrades.Contains(request.ResultItem)) : (request.ResultItem != inventoryItemRecord.Item))
		{
			throw new InvalidDataException("Awakening result is not a PVF upgrade choice");
		}
		if ((object)equipment.FindEquipment(request.ResultItem) == null || awakeningQuote.Rate != 100)
		{
			throw new InvalidDataException("Unsupported awakening outcome rule");
		}
		if (request.Space == 3 && flag2 && Inventory != null)
		{
			byte[] state = EquipmentAwakeningCn115.Apply(inventoryItemRecord.State, 0, request.ResultItem, upgrade: true);
			if (!Inventory.CanPlace(character, inventoryItemRecord with
			{
				Item = request.ResultItem,
				State = state
			}, inventoryItemRecord.Address))
			{
				throw new InvalidDataException("Character cannot wear the awakened equipment");
			}
		}
		if (BulkPayments is { } bulk)
        {
            var costs = awakeningQuote.Materials.GroupBy(m => m.Item).ToDictionary(g => g.Key, g => g.Sum(m => (long)m.Count));
            var payment = bulk.QuoteSelected(character, source, costs, useAlternatives: true);
            var bag = payment.Bag;
            byte[] updated = EquipmentAwakeningCn115.Apply(inventoryItemRecord.State,
                flag2 ? (byte)0 : checked((byte)(b + 1)), request.ResultItem, flag2);
            return store.EnhanceOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, updated,
                bag.Materials, bag.Gold, bag.GoldCost, bag.Shared, EquipmentAwakeningCn115.Success(), request.ResultItem,
                accountGold: bag.AccountGold, vaultMaterials: payment.Vault, vaultInitialCapacity: bulk.Capacity)
                ?? throw new InvalidDataException("Awakening equipment or materials changed before commit");
        }
        uint num = checked((uint)store.Gold(character.AccountId, character.Id));
		uint num2 = 0u;
		List<EquipmentMaterialConsumption> list = new List<EquipmentMaterialConsumption>();
		List<EquipmentSharedConsumption> list2 = new List<EquipmentSharedConsumption>();
		foreach (IGrouping<uint, PvfEquipment115.Material> cost in from m in awakeningQuote.Materials
			group m by m.Item)
		{
			uint num3 = cost.Aggregate(0u, (uint total, PvfEquipment115.Material m) => checked(total + m.Count));
			if (num3 == 0)
			{
				continue;
			}
			if (cost.Key == 0)
			{
				num2 = num3;
				continue;
			}
			if (SqliteAccountMaterialStore.Contains(cost.Key))
			{
				uint valueOrDefault = dictionary.GetValueOrDefault(cost.Key);
				if (valueOrDefault < num3)
				{
					throw new InvalidDataException("Insufficient shared awakening materials");
				}
				list2.Add(new EquipmentSharedConsumption(cost.Key, valueOrDefault, num3));
				continue;
			}
			PvfContentRecord source2 = stackables.FindStackable(cost.Key) ?? throw new InvalidDataException("Missing awakening material definition");
			PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(source2);
			foreach (InventoryItemRecord item in from i in source
				where i.Item == cost.Key && Cn115MaterialInventory.CanConsume(i, rule)
				orderby i.Address.Slot
				select i)
			{
				if (item.State.Length != 212 || item.Sockets.Length != 0 || item.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item || Cn115ItemExpiration.IsExpired(item.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, options.LocalPermanentItems))
				{
					continue;
				}
				uint num4 = Math.Min(num3, BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6)));
				if (num4 != 0)
				{
					list.Add(new EquipmentMaterialConsumption(item, num4));
					num3 -= num4;
					if (num3 == 0)
					{
						break;
					}
				}
			}
			if (num3 == 0)
			{
				continue;
			}
			throw new InvalidDataException("Insufficient bag awakening materials");
		}
		if (num < num2)
		{
			throw Cn115EquipmentGold.Insufficient("Insufficient awakening gold", num2, false);
		}
		byte[] replacement = EquipmentAwakeningCn115.Apply(inventoryItemRecord.State, (byte)((!flag2) ? checked((byte)(b + 1)) : 0), request.ResultItem, flag2);
		return store.EnhanceOnce(character.AccountId, character.Id, key, identity, inventoryItemRecord, replacement, list, num, num2, list2, EquipmentAwakeningCn115.Success(), request.ResultItem) ?? throw new InvalidDataException("Awakening equipment or materials changed before commit");
	}
}
