using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115EquipmentCosts(SqliteInventoryStore store, Cn115ShopInventory delivery, Cn115BootstrapOptions options)
{
	public sealed record Plan(uint Gold, uint GoldCost, EquipmentMaterialConsumption[] Materials, EquipmentSharedConsumption[] Shared, (uint Item, uint Count)[] Credits)
	{
		public EquipmentAccountGoldConsumption? AccountGold { get; init; }
	}

	public Plan Quote(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, IReadOnlyDictionary<uint, long> costs, bool useAccountVaultGold = false)
		=> QuoteCore(character, items, costs, useAccountVaultGold, readOnly: false, null);

	internal Plan QuoteReadOnly(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, IReadOnlyDictionary<uint, long> costs, TimeProvider time)
		=> QuoteCore(character, items.Where(i => !SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space)).ToArray(), costs, useAccountVaultGold: false, readOnly: true, time);

	private Plan QuoteCore(CharacterRecord character, IReadOnlyList<InventoryItemRecord> items, IReadOnlyDictionary<uint, long> costs, bool useAccountVaultGold, bool readOnly, TimeProvider? time)
	{
		IReadOnlyDictionary<uint, uint>? dictionary = readOnly ? null : store.SharedMaterials(character.AccountId);
		IReadOnlyList<InventoryItemRecord>? common = null;
		checked
		{
			Cn115EquipmentGold.Plan plan = Cn115EquipmentGold.Quote(store, character, (uint)costs.GetValueOrDefault(0u), useAccountVaultGold);
			List<EquipmentMaterialConsumption> list = new List<EquipmentMaterialConsumption>();
			List<EquipmentSharedConsumption> list2 = new List<EquipmentSharedConsumption>();
			foreach (KeyValuePair<uint, long> item2 in costs.Where((KeyValuePair<uint, long> c) => c.Key != 0 && c.Value > 0))
			{
				var (item, num3) = item2;
				uint num4 = (uint)num3;
				if (SqliteAccountMaterialStore.Contains(item))
				{
					dictionary ??= store.PreviewSharedMaterials(character.AccountId);
					uint valueOrDefault = dictionary.GetValueOrDefault(item);
					if (valueOrDefault < num4)
					{
						throw new InvalidDataException("Insufficient shared equipment material");
					}
					list2.Add(new EquipmentSharedConsumption(item, valueOrDefault, num4));
					continue;
				}
				PvfContentRecord source = delivery.Stackable(item) ?? throw new InvalidDataException("Missing equipment material definition");
				PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(source);
				uint num5 = num4;
				IReadOnlyList<InventoryItemRecord> second;
				if (!delivery.UsesAccountCommonItems)
				{
					IReadOnlyList<InventoryItemRecord> readOnlyList = Array.Empty<InventoryItemRecord>();
					second = readOnlyList;
				}
				else
				{
					second = readOnly ? common ??= store.PreviewAccountCommonItems(character.AccountId) : store.AccountCommonItems(character.AccountId);
				}
				foreach (InventoryItemRecord item3 in from i in items.Concat(second).DistinctBy((InventoryItemRecord i) => i.Instance)
					where i.Item == item && Cn115MaterialInventory.CanConsume(i, rule)
					orderby i.Address.Slot
					select i)
				{
					if (item3.State.Length != 212 || item3.Sockets.Length != 0 || item3.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(item3.State.AsSpan(2)) != item || Cn115ItemExpiration.IsExpired(item3.State, rule.ExpirationLocal, time?.GetUtcNow() ?? DateTimeOffset.UtcNow, options.LocalPermanentItems))
					{
						continue;
					}
					uint num6 = Math.Min(num5, BinaryPrimitives.ReadUInt32LittleEndian(item3.State.AsSpan(6)));
					if (num6 != 0)
					{
						list.Add(new EquipmentMaterialConsumption(item3, num6));
						num5 = unchecked(num5 - num6);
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
				throw new InvalidDataException("Insufficient bag equipment material");
			}
			return new Plan(plan.WalletBefore, plan.WalletCost, list.ToArray(), list2.ToArray(), (from c in costs
				where c.Key != 0 && c.Value < 0
				select (Key: c.Key, (uint)(-c.Value))).ToArray())
			{
				AccountGold = plan.AccountGold
			};
		}
	}
}
