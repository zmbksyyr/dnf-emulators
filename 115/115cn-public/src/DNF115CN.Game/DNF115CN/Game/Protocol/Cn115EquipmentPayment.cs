using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115EquipmentPayment
{
	public sealed record Plan(uint GoldBefore, uint GoldCost, EquipmentMaterialConsumption[] Materials, EquipmentSharedConsumption[] Shared);

	public static Plan Quote(SqliteInventoryStore store, CharacterRecord character, PvfContentStore stackables, IReadOnlyList<InventoryItemRecord> items, IReadOnlyDictionary<uint, uint> costs, bool neverExpire, DateTimeOffset now, InventoryItemRecord? ticket = null, bool allowMaterialMetadata = false)
	{
		uint num = checked((uint)store.Gold(character.AccountId, character.Id));
		uint valueOrDefault = costs.GetValueOrDefault(0u);
		if (valueOrDefault > num)
		{
			throw new InvalidDataException("Insufficient equipment-operation gold");
		}
		List<EquipmentMaterialConsumption> list = new List<EquipmentMaterialConsumption>();
		List<EquipmentSharedConsumption> list2 = new List<EquipmentSharedConsumption>();
		IReadOnlyDictionary<uint, uint> dictionary = (costs.Keys.Any(SqliteAccountMaterialStore.Contains) ? store.SharedMaterials(character.AccountId) : null);
		// Character and account-common items are stored in separate SQLite tables.
		// Their instance IDs can overlap, so deduplicate only within the same
		// inventory space. Otherwise a normal bag item can shadow a valid pass.
		InventoryItemRecord[] source = items.Concat(store.AccountCommonItems(character.AccountId))
			.DistinctBy((InventoryItemRecord i) => (i.Address.Space, i.Instance)).ToArray();
		foreach (KeyValuePair<uint, uint> item in costs.Where((KeyValuePair<uint, uint> c) => c.Key != 0 && c.Value != 0))
		{
			var (id, num4) = item;
			if (SqliteAccountMaterialStore.Contains(id))
			{
				uint valueOrDefault2 = dictionary.GetValueOrDefault(id);
				if (valueOrDefault2 < num4)
				{
					throw new InvalidDataException($"Insufficient shared equipment materials: item={id} required={num4} available={valueOrDefault2}");
				}
				list2.Add(new EquipmentSharedConsumption(id, valueOrDefault2, num4));
				continue;
			}
			PvfContentRecord source2 = stackables.FindStackable(id) ?? throw new InvalidDataException("Missing equipment material PVF");
			PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(source2);
			uint num5 = num4;
			foreach (InventoryItemRecord item2 in from i in source
				where i.Item == id && Cn115MaterialInventory.CanConsume(i, rule) && ((object)ticket == null || i.Instance == ticket.Instance)
				orderby i.Address.Slot
				select i)
			{
				if (item2.State.Length != 212 || (!allowMaterialMetadata && (item2.Sockets.Length != 0 || item2.Auxiliary.Length != 0)) || BinaryPrimitives.ReadUInt32LittleEndian(item2.State.AsSpan(2)) != id || Cn115ItemExpiration.IsExpired(item2.State, rule.ExpirationLocal, now, neverExpire))
				{
					continue;
				}
				uint num6 = Math.Min(num5, BinaryPrimitives.ReadUInt32LittleEndian(item2.State.AsSpan(6)));
				if (num6 != 0)
				{
					list.Add(new EquipmentMaterialConsumption(item2, num6));
					num5 -= num6;
					if (num5 == 0)
					{
						break;
					}
				}
			}
			if (num5 == 0)
			{
				continue;
			}
			throw new InvalidDataException($"Insufficient usable carried equipment materials: item={id} required={num4} available={num4 - num5}");
		}
		return new Plan(num, valueOrDefault, list.ToArray(), list2.ToArray());
	}
}
