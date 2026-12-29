using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ShopInventory(PvfContentStore stackables, Cn115Inventory equipment, Cn115BootstrapOptions options)
{
	public sealed record SlotRange(byte Space, short First, short Last);

	public bool UsesAccountCommonItems => equipment.AccountCommonItemsEnabled;

	public uint DefaultStackLimit => options.ShopDefaultStackLimit;

	public PvfContentRecord? Stackable(uint item)
	{
		return stackables.FindStackable(item);
	}

	public bool IsSkinSlotTicket(uint item)
	{
		PvfContentRecord pvfContentRecord = Stackable(item);
		if ((object)pvfContentRecord == null)
		{
			return false;
		}
		try
		{
			PvfSkinSlotTicket.Read(pvfContentRecord, equipment.ItemsNeverExpire);
			return true;
		}
		catch (InvalidDataException)
		{
			return false;
		}
	}

	public SlotRange Destination(uint item, int? avatarLastSlot = null)
	{
		if (item == 1)
		{
			return new SlotRange(0, 1, 1);
		}
		PvfEquipmentRules.Rule rule = equipment.Rule(item);
		if ((object)rule != null)
		{
			return EquipmentDestination(item, rule, avatarLastSlot);
		}
		return StackableDestination(equipment.AccountCommonItemsEnabled, options, item, PvfStackableInventoryRules.Read(Stackable(item) ?? throw new InvalidDataException($"Missing item {item}")));
	}

	private SlotRange EquipmentDestination(uint item, PvfEquipmentRules.Rule rule, int? avatarLastSlot = null)
	{
		TownEquipmentCn115.Shape shape = equipment.Shape(item);
		byte b = (byte)((shape == TownEquipmentCn115.Shape.Avatar) ? 1u : ((shape == TownEquipmentCn115.Shape.Creature || rule.Type.StartsWith("[artifact ", StringComparison.Ordinal)) ? 7u : 0u));
		int num = ((b == 0) ? 9 : 0);
		int num2 = b switch
		{
			7 => options.CreatureBagLastSlot, 
			1 => Math.Min(639, avatarLastSlot ?? options.AvatarBagLastSlot), 
			_ => options.EquipmentBagLastSlot, 
		};
		if (b == 7)
		{
			(int, int)? tuple = Cn115CreatureSlots.Range(rule.Type, options.CreatureBagLastSlot);
			if (tuple.HasValue)
			{
				(num, num2) = tuple.GetValueOrDefault();
			}
		}
		if (rule.Type == "[odd]")
		{
			(short, short) tuple3 = equipment.OddBagRange(item) ?? throw new InvalidDataException("Missing odd mounting category");
			return new SlotRange(47, tuple3.Item1, tuple3.Item2);
		}
		return checked(new SlotRange(b, (short)num, (short)num2));
	}

	internal static SlotRange StackableDestination(bool accountCommonEnabled, Cn115BootstrapOptions options, uint item, PvfStackableInventoryRules.Rule rule)
	{
		if (accountCommonEnabled && (rule.AccountCommon || rule.AccountInventory))
		{
			byte space = (byte)(rule.AccountInventory ? 44u : 45u);
			return new SlotRange(space, 0, SqliteAccountCommonItemStore.MaximumSlot(space));
		}
		if (SqliteAccountMaterialStore.Contains(item))
		{
			short num = checked((short)(363 + SqliteAccountMaterialStore.ItemIds.ToList().IndexOf(item)));
			return new SlotRange(36, num, num);
		}
		(short, short) tuple = Cn115StackableSlots.Range(rule, options);
		return new SlotRange(Cn115StackableSlots.Space(rule), tuple.Item1, tuple.Item2);
	}

	public string? Reject(uint item, bool allowQuest = false)
	{
		if (item == 1 || (object)equipment.Rule(item) != null)
		{
			return null;
		}
		PvfContentRecord pvfContentRecord = Stackable(item);
		if ((object)pvfContentRecord == null)
		{
			return $"Missing item {item}";
		}
		PvfStackableInventoryRules.Rule rule;
		try
		{
			rule = PvfStackableInventoryRules.Read(pvfContentRecord);
		}
		catch (InvalidDataException ex)
		{
			return ex.Message;
		}
		if (!options.LocalPermanentItems)
		{
			DateTime? expirationLocal = rule.ExpirationLocal;
			if (expirationLocal.HasValue)
			{
				DateTime valueOrDefault = expirationLocal.GetValueOrDefault();
				if (DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime >= valueOrDefault)
				{
					return $"Expired item {item}";
				}
			}
		}
		bool flag = rule.Type == "[premium]" || (!allowQuest && rule.Type == "[quest]");
		if (!flag)
		{
			flag = ((item - 2660296 <= 2 || item == 2683675) ? true : false);
		}
		if (flag)
		{
			return "Non-inventory purchase type " + rule.Type;
		}
		if (Cn110VirtualItemRemediation.IsWorldMapRewardPreview(pvfContentRecord))
		{
			return "Non-inventory worldmap reward preview item";
		}
		return null;
	}

	public Cn115StackGrantPlanner.Plan? Plan(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<(uint Item, uint Count)> rewards, IReadOnlyDictionary<uint, byte>? avatarOptions = null, IReadOnlyList<MailAttachment>? preserved = null, uint? equipmentQuality = null, bool allowQuestItems = false, Func<uint, byte[], byte[]>? initializeState = null, int? avatarLastSlot = null, bool quickSlotFallback = false)
	{
		return PlanCore(stored.Where((InventoryItemRecord i) => !SqliteAccountCommonItemStore.IsAccountSpace(i.Address.Space)).ToArray(), rewards, avatarOptions, preserved, equipmentQuality, allowQuestItems, initializeState, avatarLastSlot, quickSlotFallback);
	}

	internal Cn115StackGrantPlanner.Plan? PlanDisjoint(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<(uint Item, uint Count)> rewards)
	{
		return PlanCore(stored, rewards);
	}

	private Cn115StackGrantPlanner.Plan? PlanCore(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<(uint Item, uint Count)> rewards, IReadOnlyDictionary<uint, byte>? avatarOptions = null, IReadOnlyList<MailAttachment>? preserved = null, uint? equipmentQuality = null, bool allowQuestItems = false, Func<uint, byte[], byte[]>? initializeState = null, int? avatarLastSlot = null, bool quickSlotFallback = false)
	{
		List<Cn115StackGrantPlanner.Grant> list = new List<Cn115StackGrantPlanner.Grant>();
		List<CashShopDelivery> list2 = new List<CashShopDelivery>();
		// PlanGroundPickup carries a frozen instance, including any legacy deadline.
		bool frozenGround = options.LocalPermanentItems && quickSlotFallback && preserved != null;
		HashSet<ItemAddress> hashSet = stored.Select((InventoryItemRecord i) => i.Address).ToHashSet();
		if (preserved != null && preserved.Count != rewards.Count)
		{
			throw new ArgumentException("Mail template count mismatch");
		}
		int num = 0;
		foreach (var reward in rewards)
		{
			uint item = reward.Item;
			uint item2 = reward.Count;
			MailAttachment mailAttachment = preserved?[num++];
			if ((object)mailAttachment != null && (mailAttachment.Item != item || mailAttachment.Quantity != item2))
			{
				throw new ArgumentException("Mail template mismatch");
			}
			if (item2 == 0)
			{
				throw new InvalidDataException("Empty delivery");
			}
			if (item == 1)
			{
				byte[] array = new byte[212];
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), item);
				list.Add(new Cn115StackGrantPlanner.Grant(item, item2, 0, 1, 1, 2147483647u, array, 0, -1));
				continue;
			}
			PvfEquipmentRules.Rule rule = equipment.Rule(item);
			if ((object)rule != null)
			{
				TownEquipmentCn115.Shape shape = equipment.Shape(item);
				SlotRange slotRange = EquipmentDestination(item, rule, avatarLastSlot);
				byte space = slotRange.Space;
				int first = slotRange.First;
				int last = slotRange.Last;
				if (item2 > last - first + 1 || item2 > 1024)
				{
					return null;
				}
				for (uint num2 = 0u; num2 < item2; num2++)
				{
					int num3;
					for (num3 = first; num3 <= last && (hashSet.Contains(new ItemAddress(space, checked((short)num3))) || (space == 7 && num3 >= 376 && num3 <= 431)); num3++)
					{
					}
					if (num3 > last)
					{
						return null;
					}
					ItemAddress itemAddress = new ItemAddress(space, checked((short)num3));
					hashSet.Add(itemAddress);
					byte[] array2;
					if ((object)mailAttachment == null)
					{
						array2 = ((shape == TownEquipmentCn115.Shape.Avatar) ? equipment.NewAvatarState(item, (avatarOptions != null && avatarOptions.TryGetValue(item, out var value)) ? new byte?(value) : ((byte?)null)) : equipment.NewItemState(item, equipmentQuality ?? options.ShopEquipmentQuality));
					}
					else
					{
						array2 = mailAttachment.State.ToArray();
					}
					if (initializeState != null)
					{
						array2 = initializeState(item, array2);
					}
					BinaryPrimitives.WriteInt16LittleEndian(array2, itemAddress.Slot);
					list2.Add(new CashShopDelivery(item, itemAddress, array2, mailAttachment?.Sockets.ToArray() ?? Array.Empty<byte>(), mailAttachment?.Auxiliary.ToArray() ?? Array.Empty<byte>())
					{
						Fusion = mailAttachment?.Fusion?.ToArray(),
						AvatarSuffix = (mailAttachment?.AvatarSuffix ?? 0)
					});
				}
				continue;
			}
			string text = Reject(item, allowQuestItems);
			if (text != null)
			{
				throw new InvalidDataException(text);
			}
			PvfContentRecord pvfContentRecord = Stackable(item);
			if (Cn110VirtualItemRemediation.IsVirtualSmartDrop(pvfContentRecord))
			{
				throw new InvalidDataException($"Cannot deliver virtual drop carrier item={item} into inventory");
			}
			PvfStackableInventoryRules.Rule rule2 = PvfStackableInventoryRules.Read(pvfContentRecord);
			SlotRange slotRange2 = StackableDestination(equipment.AccountCommonItemsEnabled, options, item, rule2);
			if (rule2.Type == "[compass]")
			{
				if (item2 > 100)
				{
					return null;
				}
				for (uint num4 = 0u; num4 < item2; num4++)
				{
					int num5;
					for (num5 = slotRange2.First; num5 <= slotRange2.Last && hashSet.Contains(new ItemAddress(slotRange2.Space, (short)num5)); num5++)
					{
					}
					if (num5 > slotRange2.Last)
					{
						return null;
					}
					ItemAddress itemAddress2 = new ItemAddress(slotRange2.Space, (short)num5);
					hashSet.Add(itemAddress2);
					byte[] array3 = mailAttachment?.State.ToArray() ?? new byte[212];
					BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(2), item);
					BinaryPrimitives.WriteInt16LittleEndian(array3, itemAddress2.Slot);
					if ((object)mailAttachment == null)
					{
						BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(6), 1u);
					}
					array3 = equipment.PrepareCompassCore(item, array3, (object)mailAttachment == null);
					list2.Add(new CashShopDelivery(item, itemAddress2, array3, mailAttachment?.Sockets.ToArray() ?? Array.Empty<byte>(), mailAttachment?.Auxiliary.ToArray() ?? Array.Empty<byte>())
					{
						Fusion = mailAttachment?.Fusion?.ToArray(),
						AvatarSuffix = (mailAttachment?.AvatarSuffix ?? 0)
					});
				}
				continue;
			}
			byte[] array4 = mailAttachment?.State.ToArray() ?? new byte[212];
			BinaryPrimitives.WriteUInt32LittleEndian(array4.AsSpan(2), item);
			if (options.LocalPermanentItems)
			{
				PvfDevilContractCatalog devilContracts = equipment.DevilContracts;
				if (devilContracts == null || !devilContracts.QuestHelpers.Contains(item))
				{
					if (!frozenGround)
						Cn115ItemExpiration.MarkPermanent(array4, rule2.ExpirationLocal.HasValue || rule2.MonthlyDeletion);
					goto IL_05a5;
				}
			}
			Cn115ItemExpiration.FillMissing(array4, Cn110WeeklyEquipmentExpiry.Deadline(pvfContentRecord, rule2.ExpirationLocal, DateTimeOffset.UtcNow));
			goto IL_05a5;
			IL_05a5:
			if (initializeState != null)
			{
				array4 = initializeState(item, array4);
			}
			bool flag = SqliteAccountMaterialStore.Contains(item);
			bool flag2 = slotRange2.Space == 0 && Cn115StackableSlots.CanPlace(rule2, 3, options);
			list.Add(Cn110StackPlacement.GroundRange(new Cn115StackGrantPlanner.Grant(item, item2, slotRange2.Space, slotRange2.First, slotRange2.Last, rule2.StackLimit ?? (flag ? int.MaxValue : options.ShopDefaultStackLimit), array4, (short)(flag2 ? 3 : 0), (short)(flag2 ? 8 : (-1))), options, quickSlotFallback));
		}
		Cn115StackGrantPlanner.Plan plan = Cn115StackGrantPlanner.Build(stored.Concat(list2.Select((CashShopDelivery i, int n) => new InventoryItemRecord(-1 - n, i.Item, i.Address, i.State, i.Sockets, i.Auxiliary))).ToArray(), list, frozenGround);
		if ((object)plan != null)
		{
			CashShopDelivery[] newItems = plan.NewItems;
			int num6 = 0;
			CashShopDelivery[] array5 = new CashShopDelivery[list2.Count + newItems.Length];
			Span<CashShopDelivery> span = CollectionsMarshal.AsSpan(list2);
			span.CopyTo(new Span<CashShopDelivery>(array5).Slice(num6, span.Length));
			num6 += span.Length;
			ReadOnlySpan<CashShopDelivery> readOnlySpan = new ReadOnlySpan<CashShopDelivery>(newItems);
			readOnlySpan.CopyTo(new Span<CashShopDelivery>(array5).Slice(num6, readOnlySpan.Length));
			num6 += readOnlySpan.Length;
			return new Cn115StackGrantPlanner.Plan(array5, plan.Updates);
		}
		return null;
	}
}
