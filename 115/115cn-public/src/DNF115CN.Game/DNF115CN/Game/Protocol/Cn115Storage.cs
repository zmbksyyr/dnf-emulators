using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115Storage(SqliteStorageStore store, Cn115Inventory inventory, Cn115ShopInventory delivery, Cn115BootstrapOptions options, PvfStorageRules? rules = null)
{
	public PvfStorageRules? Rules => rules;

	public static bool IsStorage(byte space)
	{
		if (space == 2 || space == 12 || space == 49)
		{
			return true;
		}
		return false;
	}

	public StorageSnapshot Read(long account, long character)
	{
		return store.Read(account, character);
	}

	public uint? ItemCount(InventoryItemRecord item)
	{
		if ((object)inventory.Equipment(item.Item) == null)
		{
			if (item.State.Length < 10)
			{
				return null;
			}
			return BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6));
		}
		return 1u;
	}

	private static ushort Capacity(StorageSnapshot s, byte space)
	{
		return space switch
		{
			2 => s.FirstCapacity, 
			49 => s.SecondCapacity, 
			12 => s.AccountCapacity, 
			_ => throw new InvalidDataException("Unknown storage space"), 
		};
	}

	private bool CanPlace(CharacterRecord character, StorageSnapshot s, InventoryItemRecord item, ItemAddress address)
	{
		if (item.State.Length != 212 || item.Sockets.Length != 0 || item.Auxiliary.Length != 0 || BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(2)) != item.Item)
		{
			return false;
		}
		PvfContentRecord pvfContentRecord = inventory.Equipment(item.Item) ?? delivery.Stackable(item.Item);
		if ((object)pvfContentRecord == null)
		{
			return false;
		}
		if (IsStorage(address.Space))
		{
			if (address.Slot < 0 || address.Slot >= Capacity(s, address.Space) || pvfContentRecord.Sections.TryGetProperty("[cannot store]", out var value) || pvfContentRecord.Sections.TryGetProperty("[cannot put in cargo]", out value))
			{
				return false;
			}
			PvfEquipmentRules.Rule rule = inventory.Rule(item.Item);
			if ((object)rule != null)
			{
				if (inventory.Shape(item.Item) == TownEquipmentCn115.Shape.Avatar || rule.Type == "[odd]")
				{
					return false;
				}
			}
			else if (PvfStackableInventoryRules.Read(pvfContentRecord).Type == "[quest]" || SqliteAccountMaterialStore.Contains(item.Item))
			{
				return false;
			}
			if (address.Space == 12)
			{
				if (item.Fusion is { Length: > 0 } || EquipmentFusionCn115.StoneId(item.State) != 0)
				{
					return false;
				}
				if (rules != null && s.AccountCapacity != 0)
				{
					PvfBoostUpTrainingItemRestrictions? trainingRestrictions = inventory.TrainingRestrictions;
					if (trainingRestrictions == null || !trainingRestrictions.Restricts(item, "restrict cargo transport"))
					{
						if (!AllowsAccountStorage(pvfContentRecord, rule != null, item.State)) return false;
                        goto IL_01fe;
					}
				}
				return false;
			}
			goto IL_01fe;
		}
		byte space = address.Space;
		if (space != 0 && space != 7 && space != 48)
		{
			return false;
		}
		if ((object)inventory.Rule(item.Item) != null)
		{
			return inventory.CanPlace(character, item, address);
		}
		PvfStackableInventoryRules.Rule rule2 = PvfStackableInventoryRules.Read(pvfContentRecord);
		if (address.Space == Cn115StackableSlots.Space(rule2))
		{
			return Cn115StackableSlots.CanPlace(rule2, address.Slot, options);
		}
		return false;
		IL_01fe:
		return true;
	}

	public StorageReceipt Move(CharacterRecord character, ItemMoveCn115.Request request, string key, byte[] identity, byte[] response, string? revision = null)
	{
		return store.Apply(character.AccountId, character.Id, key, identity, revision, (StorageSnapshot s) => MovePlan(character, s, request, response));
	}

	private StoragePlan MovePlan(CharacterRecord character, StorageSnapshot s, ItemMoveCn115.Request r, byte[] response)
	{
		ItemAddress from = new ItemAddress(r.Bag, r.Slot);
		ItemAddress to = new ItemAddress(r.OtherBag, r.OtherSlot);
		if ((!IsStorage(r.Bag) && !IsStorage(r.OtherBag)) || from == to || r.AppearanceFlag != 0)
		{
			throw new InvalidDataException("Invalid storage move");
		}
		InventoryItemRecord inventoryItemRecord = s.Items.SingleOrDefault((InventoryItemRecord x) => x.Address == from);
		InventoryItemRecord inventoryItemRecord2 = s.Items.SingleOrDefault((InventoryItemRecord x) => x.Address == to);
		if ((inventoryItemRecord?.Item ?? 0) != r.Item || (inventoryItemRecord2?.Item ?? 0) != r.OtherItem || ((object)inventoryItemRecord == null && (object)inventoryItemRecord2 == null))
		{
			throw new InvalidDataException("Storage contents changed");
		}
		SelectBeadSlot(character, s, inventoryItemRecord, r.Count, ref to, ref inventoryItemRecord2);
		bool swap = r.Count == 0 || inventoryItemRecord == null || inventory.Rule(inventoryItemRecord.Item) != null ||
            (inventoryItemRecord2 != null && inventoryItemRecord2.Item != inventoryItemRecord.Item);
        if ((inventoryItemRecord != null && !CanPlace(character, s, inventoryItemRecord, to)) ||
            (swap && inventoryItemRecord2 != null && !CanPlace(character, s, inventoryItemRecord2, from)))
		{
			throw new InvalidDataException("Item cannot be stored at destination");
		}
		List<StorageItemChange> list = new List<StorageItemChange>();
		List<InventoryItemRecord> list2 = new List<InventoryItemRecord>();
		uint num = (((object)inventoryItemRecord == null || (object)inventory.Rule(inventoryItemRecord.Item) != null) ? 1u : BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6)));
		if (swap)
		{
			if (r.Count != 0 && ((object)inventoryItemRecord == null || r.Count != num))
			{
				throw new InvalidDataException("Cannot split equipment or swap a partial stack");
			}
			if ((object)inventoryItemRecord != null)
			{
				list.Add(new StorageItemChange(inventoryItemRecord.Instance, inventoryItemRecord with
				{
					Address = to
				}));
			}
			if ((object)inventoryItemRecord2 != null)
			{
				list.Add(new StorageItemChange(inventoryItemRecord2.Instance, inventoryItemRecord2 with
				{
					Address = from
				}));
			}
		}
		else
		{
			if (r.Count > num)
			{
				throw new InvalidDataException("Insufficient stack");
			}
			uint num2 = PvfStackableInventoryRules.Read(delivery.Stackable(inventoryItemRecord.Item)).StackLimit ?? options.ShopDefaultStackLimit;
			byte[] array = inventoryItemRecord.State.ToArray();
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - r.Count);
			if ((object)inventoryItemRecord2 == null && r.Count == num)
			{
				list.Add(new StorageItemChange(inventoryItemRecord.Instance, inventoryItemRecord with
				{
					Address = to
				}));
			}
			else
			{
				list.Add(new StorageItemChange(inventoryItemRecord.Instance, (r.Count == num) ? null : inventoryItemRecord with
				{
					State = array
				}));
				if ((object)inventoryItemRecord2 == null)
				{
					if (r.Count > num2)
					{
						throw new InvalidDataException("Stack limit exceeded");
					}
					byte[] array2 = inventoryItemRecord.State.ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), r.Count);
					list2.Add(inventoryItemRecord with
					{
						Instance = 0L,
						Address = to,
						State = array2
					});
				}
				else
				{
					if (!Cn110StackCompatibility.Items(inventoryItemRecord, inventoryItemRecord2))
					{
						throw new InvalidDataException("Different instance metadata cannot merge");
					}
					uint num3 = checked(BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord2.State.AsSpan(6)) + r.Count);
					if (num3 > num2)
					{
						throw new InvalidDataException("Stack limit exceeded");
					}
					byte[] array3 = inventoryItemRecord2.State.ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(6), num3);
					list.Add(new StorageItemChange(inventoryItemRecord2.Instance, inventoryItemRecord2 with
					{
						State = array3
					}));
				}
			}
		}
		return new StoragePlan(list, list2, response);
	}

	public StorageReceipt Sort(long account, long character, byte space, short[] permutation, string key, string? revision = null, byte[]? response = null)
	{
		return store.Apply(account, character, key, JsonSerializer.SerializeToUtf8Bytes(new { space, permutation }), revision, (StorageSnapshot s) =>
		{
			int capacity = Capacity(s, space);
			if (permutation.Length > capacity || permutation.Distinct().Count() != permutation.Length || permutation.Any((short i) => i < 0 || i >= capacity) || s.Items.Any((InventoryItemRecord i) => i.Address.Space == space && !permutation.Contains(i.Address.Slot)))
			{
				throw new InvalidDataException("Sort must include every occupied storage slot exactly once");
			}
			Dictionary<short, short> inverse = permutation.Select((short source, int destination) => (source: source, destination: destination)).ToDictionary(((short source, int destination) x) => x.source, ((short source, int destination) x) => checked((short)x.destination));
			return new StoragePlan((from x in s.Items
				where x.Address.Space == space
				select new StorageItemChange(x.Instance, x with
				{
					Address = new ItemAddress(space, Cn110InventorySortLocks.SortDestination(x, inverse[x.Address.Slot]))
				})).ToArray(), Array.Empty<InventoryItemRecord>(), response ?? Array.Empty<byte>());
		});
	}

	public static (int First, int End)? SortWindow(byte space, byte category, int count)
	{
		switch (space)
		{
		case 0:
			switch (category)
			{
			case 1:
				return (9, 65);
			case 2:
				return (65, 121);
			case 3:
				return (121, 177);
			case 4:
				return (177, 233);
			case 10:
				return (233, 289);
			case 9:
				return (289, count);
			}
			break;
		case 1:
			if (category != 8)
			{
				break;
			}
			return (0, count);
		case 7:
			switch (category)
			{
			case 5:
				return (0, 320);
			case 6:
				return (320, 376);
			case 7:
				return (376, 432);
			}
			break;
		case 2:
		case 49:
			return (0, 264);
		case 47:
			return Cn110WeiyangBagSort.Window(category);
		case 12:
			return (0, count);
		}
		return null;
	}

	public StorageReceipt ClientSort(CharacterRecord character, StorageCommandCn115.SortRequest request, string key, byte[] response)
	{
		return store.Apply(character.AccountId, character.Id, key, JsonSerializer.SerializeToUtf8Bytes(new { request.Space, request.Category, request.Destinations }), null, (StorageSnapshot s) =>
		{
			short[] to = request.Destinations;
			(int, int) tuple = SortWindow(request.Space, request.Category, to.Length) ?? throw new InvalidDataException("Unsupported sort container");
			if (to.Length == 0)
			{
				return new StoragePlan(Array.Empty<StorageItemChange>(), Array.Empty<InventoryItemRecord>(), response);
			}
			if (request.Space == 1 && to.Length > inventory.AvatarLastSlot(character) + 1)
			{
				throw new InvalidDataException("C20 exceeds the owned avatar container capacity");
			}
			int first = tuple.Item1;
			int end = Math.Min(tuple.Item2, to.Length);
			if (first >= end || to.Distinct().Count() != to.Length)
			{
				throw new InvalidDataException("C20 is not a permutation");
			}
			int num = 0;
			while (num < to.Length)
			{
				bool num2;
				if (num < first || num >= end)
				{
					num2 = to[num] != num;
				}
				else
				{
					if (to[num] < first)
					{
						goto IL_0192;
					}
					num2 = to[num] >= end;
				}
				if (!num2)
				{
					num++;
					continue;
				}
				goto IL_0192;
				IL_0192:
				throw new InvalidDataException("C20 moves a slot outside its page");
			}
			return new StoragePlan((from x in s.Items
				where x.Address.Space == request.Space && x.Address.Slot >= first && x.Address.Slot < end && to[x.Address.Slot] != x.Address.Slot
				select new StorageItemChange(x.Instance, x with
				{
					Address = new ItemAddress(request.Space, Cn110InventorySortLocks.SortDestination(x, to[x.Address.Slot]))
				})).ToArray(), Array.Empty<InventoryItemRecord>(), response);
		});
	}

	public StorageReceipt SetCapacity(long account, long character, byte space, ushort capacity, string key, string revision)
	{
		return store.Apply(account, character, key, JsonSerializer.SerializeToUtf8Bytes(new { space, capacity }), revision, (StorageSnapshot s) =>
		{
			if (space == 12)
			{
				if (rules == null || s.AccountGold > rules.GoldLimit(capacity))
				{
					throw new InvalidDataException("Invalid shared storage capacity or gold");
				}
			}
			else
			{
				byte b = space;
				bool flag = ((b == 2 || b == 49) ? true : false);
				if (!flag || !PvfStorageRules.PersonalCapacity(capacity))
				{
					throw new InvalidDataException("Invalid personal storage tier");
				}
			}
			return new StoragePlan(Array.Empty<StorageItemChange>(), Array.Empty<InventoryItemRecord>(), Array.Empty<byte>(), (space == 2) ? new ushort?(capacity) : ((ushort?)null), (space == 49) ? new ushort?(capacity) : ((ushort?)null), (space == 12) ? new ushort?(capacity) : ((ushort?)null));
		});
	}

	public StorageReceipt Gold(long account, long character, uint amount, bool deposit, string key, string? revision = null, byte[]? response = null)
	{
		return store.Apply(account, character, key, JsonSerializer.SerializeToUtf8Bytes(new { amount, deposit }), revision, (StorageSnapshot s) =>
		{
			if (rules == null || amount == 0 || (deposit ? (amount > s.CharacterGold) : (amount > s.AccountGold)))
			{
				throw new InvalidDataException("Insufficient gold or storage unavailable");
			}
			uint num = (deposit ? checked(s.AccountGold + amount) : (s.AccountGold - amount));
			uint value = (deposit ? (s.CharacterGold - amount) : checked(s.CharacterGold + amount));
			if (num > rules.GoldLimit(s.AccountCapacity))
			{
				throw new InvalidDataException("PVF storage gold limit exceeded");
			}
			StorageItemChange[] changes = Array.Empty<StorageItemChange>();
			InventoryItemRecord[] added = Array.Empty<InventoryItemRecord>();
			byte[]? response2 = response ?? Array.Empty<byte>();
			uint? accountGold = num;
			uint? characterGold = value;
			return new StoragePlan(changes, added, response2, null, null, null, accountGold, characterGold);
		});
	}

	public StorageReceipt UpgradeAccount(CharacterRecord character, bool create, string key, byte[] response)
	{
		return store.Apply(character.AccountId, character.Id, key, JsonSerializer.SerializeToUtf8Bytes(new { create }), null, (StorageSnapshot s) =>
		{
			if (rules == null || character.Level < rules.RequiredLevel || create != (s.AccountCapacity == 0))
			{
				throw new InvalidDataException("Account storage upgrade unavailable");
			}
			int num = ((s.AccountCapacity == 0) ? (-1) : rules.Tiers.ToList().FindIndex((PvfStorageRules.Tier t) => t.Capacity == s.AccountCapacity));
			if ((s.AccountCapacity != 0 && num < 0) || num + 1 >= rules.Tiers.Count)
			{
				throw new InvalidDataException("No next account storage tier");
			}
			PvfStorageRules.Tier tier = rules.Tiers[num + 1];
			if (tier.Ticket > 0 || tier.Cost > s.CharacterGold || (tier.Cost == 0 && tier.MaterialCount == 0))
			{
				throw new InvalidDataException("Upgrade requires a ticket or sufficient funds");
			}
			Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
			if (tier.MaterialCount != 0)
			{
				if (tier.Material <= 0 || !SqliteAccountMaterialStore.Contains((uint)tier.Material))
				{
					throw new InvalidDataException("Unsupported storage upgrade material");
				}
				dictionary.Add((uint)tier.Material, tier.MaterialCount);
			}
			StorageItemChange[] changes = Array.Empty<StorageItemChange>();
			InventoryItemRecord[] added = Array.Empty<InventoryItemRecord>();
			byte[] response2 = response;
			ushort? accountCapacity = tier.Capacity;
			uint? characterGold = s.CharacterGold - tier.Cost;
			IReadOnlyDictionary<uint, uint> materialCosts = dictionary;
			return new StoragePlan(changes, added, response2, null, null, accountCapacity, null, characterGold, materialCosts);
		});
	}

	public StorageExpansionGrant? AccountPurchase(CharacterRecord character, uint commodity, uint quantity)
	{
		if (rules == null || !rules.Tiers.Any((PvfStorageRules.Tier t) => t.Ticket == commodity))
		{
			return null;
		}
		StorageSnapshot s = Read(character.AccountId, character.Id);
		int num = rules.Tiers.ToList().FindIndex((PvfStorageRules.Tier t) => t.Capacity == s.AccountCapacity);
		if (quantity != 1 || character.Level < rules.RequiredLevel || num < 0 || num + 1 >= rules.Tiers.Count || rules.Tiers[num + 1].Ticket != commodity)
		{
			throw new InvalidDataException("Account storage purchase requires the next PVF tier");
		}
		return new StorageExpansionGrant(12, s.AccountCapacity, rules.Tiers[num + 1].Capacity);
	}

	public StorageExpansionGrant? PersonalPurchase(CharacterRecord character, uint commodity, uint quantity, PvfPersonalStorageCatalog? catalog)
	{
		PvfPersonalStorageCatalog.Upgrade upgrade = catalog?.Find(commodity);
		if ((object)upgrade == null)
		{
			return null;
		}
		ushort num = Capacity(Read(character.AccountId, character.Id), upgrade.Space);
		if (quantity != 1 || num != upgrade.Before)
		{
			throw new InvalidDataException("Personal storage purchase requires exactly the next tier");
		}
		return new StorageExpansionGrant(upgrade.Space, num, upgrade.After);
	}

	public Task SendPersonalCapacityAsync(GameConnectionState connection, CharacterRecord character, byte space, CancellationToken ct)
	{
		byte[] array = PersonalStorageUpgradeCn115.Build(space, Capacity(Read(character.AccountId, character.Id), space));
		return connection.Sink.SendAsync(GamePacketCn115.Seal(0, 66, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 66, array, encrypt: true)), "CN115 persisted personal storage capacity", ct);
	}

	public static byte[][] Bodies(StorageSnapshot s)
	{
		return new byte[3] { 2, 49, 12 }.Select((byte space) => StorageListCn115.Build(space, Capacity(s, space), (space == 12) ? s.AccountGold : 0u, s.Items.Where((InventoryItemRecord i) => i.Address.Space == space).Select((InventoryItemRecord i) =>
		{
			byte[] array = i.State.ToArray();
			if (array.Length != 212)
			{
				throw new InvalidDataException("Invalid stored instance");
			}
			BinaryPrimitives.WriteInt16LittleEndian(array, i.Address.Slot);
			return array;
		}).ToArray())).ToArray();
	}

	public Task SendAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		return SendAsync(connection, character, selection: false, ct);
	}

	public Task SendSelectionAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		return SendAsync(connection, character, selection: true, ct);
	}

	public Task SendAccountAsync(GameConnectionState connection, CharacterRecord character, CancellationToken ct)
	{
		return SendAsync(connection, character, selection: false, ct, (byte)12);
	}

	private async Task SendAsync(GameConnectionState connection, CharacterRecord character, bool selection, CancellationToken ct, byte? onlySpace = null)
	{
		StorageSnapshot storageSnapshot = Read(character.AccountId, character.Id);
		if (inventory.Creatures != null)
		{
			storageSnapshot = storageSnapshot with
			{
				Items = inventory.Creatures.Project(character, storageSnapshot.Items)
			};
		}
		byte[][] array = Bodies(storageSnapshot);
		byte[][] array2 = array;
		foreach (byte[] array3 in array2)
		{
			if (onlySpace.HasValue)
			{
				byte valueOrDefault = onlySpace.GetValueOrDefault();
				if (array3[0] != valueOrDefault)
				{
					continue;
				}
			}
			if (array3[0] == 12 && BinaryPrimitives.ReadUInt16LittleEndian(array3.AsSpan(1)) == 0)
			{
				continue;
			}
			byte b = array3[0];
			bool flag = ((b == 2 || b == 49) ? true : false);
			bool flag2 = !flag || BinaryPrimitives.ReadUInt16LittleEndian(array3.AsSpan(3)) != 0;
			byte[] array4;
			if (flag2)
			{
				using MemoryStream memoryStream = new MemoryStream();
				using (ZLibStream zLibStream = new ZLibStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
				{
					zLibStream.Write(array3);
				}
				array4 = memoryStream.ToArray();
			}
			else
			{
				array4 = StorageInitializationCn115.Build(array3[0], BinaryPrimitives.ReadUInt16LittleEndian(array3.AsSpan(1)));
			}
			byte[] array5 = new byte[(array4.Length + 7) / 8 * 8];
			array4.CopyTo(array5, 0);
			byte[] array6 = Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, 13, array5, encrypt: true);
			await connection.Sink.SendAsync(GamePacketCn115.Seal(0, 13, array6, flag2), $"CN115 persisted storage space={array3[0]} selection={selection} compressed={flag2}", ct);
		}
	}
}
