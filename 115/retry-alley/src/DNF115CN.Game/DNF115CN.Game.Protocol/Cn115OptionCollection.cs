using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115OptionCollection(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, PvfEquipmentOptions options, PvfOptionCollectionCatalog rules)
{
	public OptionCollectionChange[] Collect(CharacterRecord character, IReadOnlyList<InventoryItemRecord> sources, bool requireCustom = false)
	{
		Dictionary<(int, ushort), int> dictionary = new Dictionary<(int, ushort), int>();
		foreach (InventoryItemRecord source in sources)
		{
			PvfContentRecord pvfContentRecord = inventory.Equipment(source.Item);
			PvfEquipmentRules.Rule rule = inventory.Rule(source.Item);
			bool flag = (object)pvfContentRecord != null;
			if (flag)
			{
				bool flag2;
				switch (rule?.MinimumLevel)
				{
				case 105:
				case 110:
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = flag2;
			}
			if (!flag || !options.IsCustom(source.Item) || !pvfContentRecord.Sections.TryGetProperty("[rarity]", out var value) || value[0][0].GetInt32() != 4)
			{
				if (requireCustom)
				{
					throw new InvalidDataException("Extraction requires custom epic equipment");
				}
				continue;
			}
			if (source.State.Length == 212 && source.Sockets.Length == 0 && source.Auxiliary.Length == 0)
			{
				byte[] fusion = source.Fusion;
				if ((fusion == null || fusion.Length <= 0) && EquipmentFusionCn115.StoneId(source.State) == 0 && BinaryPrimitives.ReadUInt32LittleEndian(source.State.AsSpan(2)) == source.Item && source.Address.Space == 0 && inventory.CanPlace(character, source, source.Address) && !Cn115ItemExpiration.IsExpired(source.State, null, DateTimeOffset.UtcNow, inventory.ItemsNeverExpire))
				{
					int num = PvfOptionCollectionCatalog.Part(pvfContentRecord);
					HashSet<ushort> hashSet = new HashSet<ushort>();
					options.ValidateSaved(source.Item, source.State);
					for (int i = 0; i < 4; i++)
					{
						ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(source.State.AsSpan(154 + i * 2));
						if (!rules.Allows(num, num2) || !hashSet.Add(num2))
						{
							throw new InvalidDataException("Invalid saved custom option");
						}
						(int, ushort) key = (num, num2);
						dictionary[key] = checked(dictionary.GetValueOrDefault(key) + 1);
					}
					continue;
				}
			}
			throw new InvalidDataException("Invalid extraction source instance");
		}
		Dictionary<(int Part, ushort Option), uint> balances = store.OptionCollection(character.AccountId, character.Id).ToDictionary((CollectedOption r) => (Part: r.Part, Option: r.Option), (CollectedOption r) => r.Count);
		return dictionary.Select<KeyValuePair<(int, ushort), int>, OptionCollectionChange>(delegate(KeyValuePair<(int Part, ushort Option), int> p)
		{
			uint valueOrDefault = balances.GetValueOrDefault(p.Key);
			if ((ulong)((long)valueOrDefault + (long)(uint)p.Value) > (ulong)rules.Maximum)
			{
				throw new InvalidDataException("Option collection capacity exceeded");
			}
			return new OptionCollectionChange(p.Key.Part, p.Key.Option, valueOrDefault, p.Value, rules.Maximum);
		}).ToArray();
	}

	public InventoryUseResult Extract(CharacterRecord character, string key, byte[] identity)
	{
		OptionCollectionCn115.ExtractRequest r = OptionCollectionCn115.Extract(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		InventoryItemRecord inventoryItemRecord = inventory.Items(character).SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(0, r.Slot) && i.Item == r.Item) ?? throw new InvalidDataException("Extraction equipment changed");
		OptionCollectionChange[] array = Collect(character, new global::_003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(inventoryItemRecord), requireCustom: true);
		if (array.Length == 0 || array.All((OptionCollectionChange c) => c.Delta == 0))
		{
			throw new InvalidDataException("Collection is full");
		}
		SqliteInventoryStore sqliteInventoryStore = store;
		long accountId = character.AccountId;
		long id = character.Id;
		EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
		uint expectedGold = checked((uint)store.Gold(character.AccountId, character.Id));
		EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
		byte[] response = new byte[1] { 1 };
		IReadOnlyList<OptionCollectionChange> collection = array;
		return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, inventoryItemRecord, null, materials, expectedGold, 0u, shared, response, null, null, null, null, null, collection) ?? throw new InvalidDataException("Extraction inventory or collection changed");
	}

	public InventoryUseResult Exchange(CharacterRecord character, string key, byte[] identity)
	{
		OptionCollectionCn115.Entry[] array = OptionCollectionCn115.Exchange(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		Dictionary<(int, ushort), uint> dictionary = store.OptionCollection(character.AccountId, character.Id).ToDictionary((CollectedOption r) => (Part: r.Part, Option: r.Option), (CollectedOption r) => r.Count);
		uint num = 0u;
		List<OptionCollectionChange> list = new List<OptionCollectionChange>();
		OptionCollectionCn115.Entry[] array2 = array;
		checked
		{
			foreach (OptionCollectionCn115.Entry entry in array2)
			{
				uint num3 = entry.Count * rules.ExchangeCost;
				uint valueOrDefault = dictionary.GetValueOrDefault((entry.Part, entry.Option));
				if (!rules.Allows(entry.Part, entry.Option) || num3 > valueOrDefault || num3 > int.MaxValue)
				{
					throw new InvalidDataException("Insufficient or invalid collection option");
				}
				num += entry.Count * rules.RewardCount;
				list.Add(new OptionCollectionChange(entry.Part, entry.Option, valueOrDefault, unchecked((int)(0 - num3)), rules.Maximum));
			}
			Cn115ShopInventory cn115ShopInventory = delivery;
			IReadOnlyList<InventoryItemRecord> stored = inventory.Items(character);
			IReadOnlyList<(uint, uint)> rewards;
			if (num != 0)
			{
				IReadOnlyList<(uint, uint)> readOnlyList = new global::_003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((rules.Reward, num));
				rewards = readOnlyList;
			}
			else
			{
				IReadOnlyList<(uint, uint)> readOnlyList = Array.Empty<(uint, uint)>();
				rewards = readOnlyList;
			}
			Cn115StackGrantPlanner.Plan plan = cn115ShopInventory.Plan(stored, rewards) ?? throw new InvalidDataException("Collection rewards do not fit inventory");
			SqliteInventoryStore sqliteInventoryStore = store;
			long accountId = character.AccountId;
			long id = character.Id;
			EquipmentMaterialConsumption[] materials = Array.Empty<EquipmentMaterialConsumption>();
			uint expectedGold = (uint)store.Gold(character.AccountId, character.Id);
			EquipmentSharedConsumption[] shared = Array.Empty<EquipmentSharedConsumption>();
			byte[] response = OptionCollectionCn115.ExchangeSuccess(rules.Reward, num, array.Length);
			IReadOnlyList<CashShopDelivery> newItems = plan.NewItems;
			IReadOnlyList<EquipmentReplacement> replacements = plan.Updates.Select((InventoryStackUpdate u) => new EquipmentReplacement(u.Before, u.After)).ToArray();
			IReadOnlyList<OptionCollectionChange> collection = list;
			return sqliteInventoryStore.EnhanceOnce(accountId, id, key, identity, null, null, materials, expectedGold, 0u, shared, response, null, null, newItems, replacements, null, collection) ?? throw new InvalidDataException("Collection or inventory changed before exchange");
		}
	}

	public Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		byte[] array = OptionCollectionCn115.Snapshot(from r in store.OptionCollection(character.AccountId, character.Id)
			select new OptionCollectionCn115.Entry(r.Part, r.Option, r.Count));
		byte[] array2 = new byte[(array.Length + 7) / 8 * 8];
		array.CopyTo(array2, 0);
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 2423, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 2423, array2, encrypt: true)), "CN115 custom option collection", ct);
	}
}
