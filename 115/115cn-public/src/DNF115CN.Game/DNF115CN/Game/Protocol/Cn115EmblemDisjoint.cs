using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EmblemDisjoint(SqliteInventoryStore store, Cn115ShopInventory delivery, PvfEmblemUpgradeCatalog catalog, Cn115BootstrapOptions options, Func<int, int, int>? random = null)
{
	public InventoryUseResult Execute(CharacterRecord character, string key, byte[] identity)
	{
		EmblemDisjointCn115.Source[] array = EmblemDisjointCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		IReadOnlyList<InventoryItemRecord> source = store.List(character.AccountId, character.Id);
		List<EquipmentReplacement> list = new List<EquipmentReplacement>();
		List<(PvfEmblemUpgradeCatalog.Disjoint, uint)> list2 = new List<(PvfEmblemUpgradeCatalog.Disjoint, uint)>();
		EmblemDisjointCn115.Source[] array2 = array;
		int num = 0;
		while (num < array2.Length)
		{
			EmblemDisjointCn115.Source row = array2[num];
			if ((long)row.Slot < 289L || row.Slot > options.ShopEmblemLastSlot)
			{
				throw new InvalidDataException("Source outside emblem compartment");
			}
			InventoryItemRecord inventoryItemRecord = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, (short)row.Slot));
			if ((object)inventoryItemRecord != null && inventoryItemRecord.Item == row.Item && inventoryItemRecord.State.Length == 212 && inventoryItemRecord.Sockets.Length == 0 && inventoryItemRecord.Auxiliary.Length == 0)
			{
				byte[] fusion = inventoryItemRecord.Fusion;
				if ((fusion == null || fusion.Length <= 0) && BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) == row.Item)
				{
					PvfContentRecord? pvfContentRecord = delivery.Stackable(row.Item) ?? throw new InvalidDataException("Missing emblem PVF");
					PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
					if (rule.Type != "[avatar emblem]" || Cn115ItemExpiration.IsExpired(inventoryItemRecord.State, rule.ExpirationLocal, DateTimeOffset.UtcNow, options.LocalPermanentItems))
					{
						throw new InvalidDataException("Not an active emblem");
					}
					if (!pvfContentRecord.Sections.TryGetProperty("[rarity]", out var value) || value.GetArrayLength() != 1 || value[0].GetArrayLength() != 1 || !value[0][0].TryGetInt32(out var rarity))
					{
						throw new InvalidDataException("Invalid emblem rarity");
					}
					PvfEmblemUpgradeCatalog.Disjoint item = catalog.DisjointRules.SingleOrDefault((PvfEmblemUpgradeCatalog.Disjoint r) => r.Rarity == rarity) ?? throw new InvalidDataException("No current PVF emblem disjoint rule");
					uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
					if ((num2 < row.Count) || row.Count > (rule.StackLimit ?? options.ShopDefaultStackLimit))
					{
						throw new InvalidDataException("Insufficient emblem quantity");
					}
					byte[] array3 = null;
					if (num2 != row.Count)
					{
						array3 = inventoryItemRecord.State.ToArray();
						BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(6), num2 - row.Count);
					}
					list.Add(new EquipmentReplacement(inventoryItemRecord, array3));
					list2.Add((item, row.Count));
					num++;
					continue;
				}
			}
			throw new InvalidDataException("Emblem source ownership or instance changed");
		}
		Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
		Func<int, int, int> roll = random ?? RandomNumberGenerator.GetInt32;
		checked
		{
			foreach (var item4 in list2)
			{
				PvfEmblemUpgradeCatalog.Disjoint item2 = item4.Item1;
				uint item3 = item4.Item2;
				uint total = 0u;
				for (uint i = 0u; i < item3; i++)
				{
					int num3 = roll(item2.Minimum, item2.Maximum + 1);
					if (num3 < item2.Minimum || num3 > item2.Maximum)
					{
						throw new InvalidDataException("Invalid emblem disjoint roll");
					}
					total += (uint)num3;
				}
				dictionary[item2.Item] = dictionary.GetValueOrDefault(item2.Item) + total;
			}
			(uint, uint)[] rewards = (from p in dictionary
				where p.Value != 0
				orderby p.Key
				select (Item: p.Key, Count: p.Value)).ToArray();
			Dictionary<long, EquipmentReplacement> byInstance = list.ToDictionary((EquipmentReplacement c) => c.Before.Instance);
			InventoryItemRecord[] stored = source.Where((InventoryItemRecord i) => !byInstance.ContainsKey(i.Instance)).Concat(from c in list
				where c.After != null
				select c.Before with
				{
					State = c.After
				}).ToArray();
			Cn115StackGrantPlanner.Plan plan = delivery.Plan(stored, rewards) ?? throw new InvalidDataException("Insufficient room for emblem materials");
			list.AddRange(plan.Updates.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After)));
			SqliteInventoryStore sqliteInventoryStore = store;
			long accountId = character.AccountId;
			long id = character.Id;
			EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
			uint expectedGold = (uint)store.Gold(character.AccountId, character.Id);
			EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
			byte[] response = EmblemDisjointCn115.Success(rewards);
			IReadOnlyList<CashShopDelivery> newItems = plan.NewItems;
			IReadOnlyList<EquipmentReplacement> replacements = list;
			return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, materials, expectedGold, 0u, shared, response, null, null, newItems, replacements) ?? throw new InvalidDataException("Emblem inventory changed before commit");
		}
	}
}
