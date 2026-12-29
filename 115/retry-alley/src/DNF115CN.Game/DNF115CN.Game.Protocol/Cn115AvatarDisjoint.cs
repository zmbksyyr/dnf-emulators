using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115AvatarDisjoint(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, PvfAvatarDisjointCatalog catalog, Func<int, int, int>? random = null)
{
	public InventoryUseResult Execute(CharacterRecord character, string key, byte[] identity)
	{
		AvatarDisjointCn115.Request request = AvatarDisjointCn115.Parse(identity);
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult;
		}
		IReadOnlyList<InventoryItemRecord> source = store.List(character.AccountId, character.Id);
		checked
		{
			InventoryItemRecord source2 = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(1, (short)request.Slot));
			if ((object)source2 != null && source2.Item == request.Item && source2.State.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(source2.State.AsSpan(2)) == source2.Item && source2.Sockets.Length == 0 && source2.Auxiliary.Length == 0)
			{
				byte[] fusion = source2.Fusion;
				if (fusion == null || fusion.Length <= 0)
				{
					if (inventory.Shape(source2.Item) == TownEquipmentCn115.Shape.Avatar)
					{
						Cn115ShopInventory.SlotRange slotRange = delivery.Destination(source2.Item);
						if ((object)slotRange != null && slotRange.Space == 1 && request.Slot >= slotRange.First && request.Slot <= slotRange.Last)
						{
							PvfContentRecord pvfContentRecord = inventory.Equipment(source2.Item) ?? throw new InvalidDataException("Missing avatar PVF");
							if (pvfContentRecord.Sections.TryGetProperty("[impossible disjoint]", out var _) || (pvfContentRecord.Sections.TryGetProperty("[impossible contents]", out var value2) && value2.EnumerateArray().SelectMany((JsonElement r) => r.EnumerateArray()).Any(delegate(JsonElement v)
							{
								bool flag3 = v.ValueKind == JsonValueKind.String;
								if (flag3)
								{
									string text = v.GetString();
									bool flag4 = ((text == "disjoint" || text == "[disjoint]") ? true : false);
									flag3 = flag4;
								}
								return flag3;
							})) || !pvfContentRecord.Sections.TryGetProperty("[grade]", out var value3) || value3.GetArrayLength() != 1 || value3[0].GetArrayLength() != 1 || !value3[0][0].TryGetInt32(out var value4) || !catalog.Rolls.TryGetValue(value4, out int[][] value5))
							{
								throw new InvalidDataException("Avatar disjoint is prohibited or has no current PVF rule");
							}
							bool flag = !inventory.ItemsNeverExpire;
							if (flag)
							{
								uint num = BinaryPrimitives.ReadUInt32LittleEndian(source2.State.AsSpan(56));
								bool flag2 = ((num == 0 || num == uint.MaxValue) ? true : false);
								flag = !flag2;
							}
							if (flag)
							{
								throw new InvalidDataException("Timed avatar disjoint is not established");
							}
							IReadOnlyDictionary<long, long> readOnlyDictionary = store.AppearanceLinks(character.AccountId, character.Id);
							if (readOnlyDictionary.ContainsKey(source2.Instance) || readOnlyDictionary.Values.Contains(source2.Instance))
							{
								throw new InvalidDataException("Avatar is supplying an equipped appearance");
							}
							Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
							int[][] array = value5;
							foreach (int[] array2 in array)
							{
								int num3 = Draw(100);
								int num4 = 0;
								while (num4 < array2.Length && num3 >= array2[num4])
								{
									num3 = unchecked(num3 - array2[num4++]);
								}
								if (num4 == array2.Length)
								{
									throw new InvalidDataException("Unresolved avatar reward grade");
								}
								uint[] array3 = catalog.Pools[PvfAvatarDisjointCatalog.Grades[num4]];
								uint key2 = array3[Draw(array3.Length)];
								dictionary[key2] = dictionary.GetValueOrDefault(key2) + 1;
							}
							Cn115StackGrantPlanner.Plan plan = delivery.Plan(source.Where((InventoryItemRecord i) => i.Instance != source2.Instance).ToArray(), dictionary.Select((KeyValuePair<uint, uint> p) => (Key: p.Key, Value: p.Value)).ToArray()) ?? throw new InvalidDataException("Insufficient emblem compartment capacity");
							AvatarDisjointCn115.Reward[] rewards = plan.NewItems.Select((CashShopDelivery r) => new AvatarDisjointCn115.Reward((ushort)r.Address.Slot, r.Item, BinaryPrimitives.ReadUInt32LittleEndian(r.State.AsSpan(6)))).Concat(plan.Updates.Select((InventoryStackUpdate r) => new AvatarDisjointCn115.Reward((ushort)r.Before.Address.Slot, r.Before.Item, BinaryPrimitives.ReadUInt32LittleEndian(r.After.AsSpan(6)) - BinaryPrimitives.ReadUInt32LittleEndian(r.Before.State.AsSpan(6))))).ToArray();
							if (plan.NewItems.Any((CashShopDelivery r) => r.Address.Space != 0) || plan.Updates.Any((InventoryStackUpdate r) => r.Before.Address.Space != 0))
							{
								throw new InvalidDataException("Avatar reward is outside the verified emblem bag");
							}
							return store.DisjointOnce(character.AccountId, character.Id, key, identity, new global::_003C_003Ez__ReadOnlySingleElementList<InventoryItemRecord>(source2), plan.NewItems, plan.Updates, (uint)store.Gold(character.AccountId, character.Id), AvatarDisjointCn115.Success(request.Slot, rewards), null, null, requireUnreferencedSources: true) ?? throw new InvalidDataException("Avatar or inventory changed before commit");
						}
					}
					throw new InvalidDataException("Source is outside the avatar compartment");
				}
			}
			throw new InvalidDataException("Missing, changed or extended avatar instance");
		}
		int Draw(int maximum)
		{
			int num5 = (random ?? new Func<int, int, int>(RandomNumberGenerator.GetInt32))(0, maximum);
			if (num5 < 0 || num5 >= maximum)
			{
				throw new InvalidDataException("Invalid avatar disjoint draw");
			}
			return num5;
		}
	}
}
