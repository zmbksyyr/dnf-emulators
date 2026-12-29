using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115ItemDiscard(SqliteInventoryStore store, Cn115Inventory inventory, Cn115ShopInventory delivery)
{
	public byte[]? Discard(CharacterRecord character, SkillMaterialRequestCn115 request, string key, byte[] identity)
	{
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, identity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult.Response;
		}
		byte list = request.List;
		bool flag = (((uint)list <= 1u || list == 7 || (uint)(list - 47) <= 1u) ? true : false);
		bool flag2 = !flag;
		if (!flag2)
		{
			int count = request.Entries.Count;
			bool flag3 = ((count > 32 || count == 0) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || request.Entries.Any((SkillMaterialEntryCn115 e) => e.Reason != 1) || request.Entries.Select((SkillMaterialEntryCn115 e) => e.Slot).Distinct().Count() != request.Entries.Count)
		{
			return null;
		}
		IReadOnlyList<InventoryItemRecord> source = inventory.Items(character);
		IReadOnlyDictionary<long, long> readOnlyDictionary = store.AppearanceLinks(character.AccountId, character.Id);
		List<InventoryConsumption> list2 = new List<InventoryConsumption>();
		foreach (SkillMaterialEntryCn115 entry in request.Entries)
		{
			if (request.List == 47 && entry.Slot >= 200)
			{
				return null;
			}
			InventoryItemRecord inventoryItemRecord = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(request.List, (short)entry.Slot));
			if ((object)inventoryItemRecord == null || inventoryItemRecord.Item != entry.Item || inventoryItemRecord.Item <= 2 || SqliteAccountMaterialStore.Contains(inventoryItemRecord.Item) || inventoryItemRecord.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(2)) != inventoryItemRecord.Item || inventoryItemRecord.State[109] != 0 || Cn110InventorySortLocks.Locked(inventoryItemRecord.State) || readOnlyDictionary.Values.Contains(inventoryItemRecord.Instance))
			{
				return null;
			}
			PvfBoostUpTrainingItemRestrictions? trainingRestrictions = inventory.TrainingRestrictions;
			if (trainingRestrictions != null && trainingRestrictions.Restricts(inventoryItemRecord, "restrict delete"))
			{
				return null;
			}
			PvfContentRecord pvfContentRecord = inventory.Equipment(inventoryItemRecord.Item);
			PvfContentRecord pvfContentRecord2 = pvfContentRecord ?? delivery.Stackable(inventoryItemRecord.Item);
			if ((object)pvfContentRecord2 == null || pvfContentRecord2.Sections.TryGetProperty("[do not delete]", out var _))
			{
				return null;
			}
			uint num;
			if ((object)pvfContentRecord != null)
			{
				if (!inventory.CanPlace(character, inventoryItemRecord, inventoryItemRecord.Address))
				{
					return null;
				}
				num = 1u;
				goto IL_0373;
			}
			Cn115ShopInventory.SlotRange slotRange = delivery.Destination(inventoryItemRecord.Item, avatarLastSlot: inventory.AvatarLastSlot(character));
			PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord2);
			if (request.List == 0)
			{
				ushort slot = entry.Slot;
				if (slot >= 3 && slot <= 8 && Cn115StackableSlots.AllowsQuickSlot(rule))
				{
					goto IL_033e;
				}
			}
			if (slotRange.Space == request.List && entry.Slot >= slotRange.First && entry.Slot <= slotRange.Last)
			{
				goto IL_033e;
			}
			goto IL_0352;
			IL_0373:
			if (entry.Count == 0 || entry.Count > num)
			{
				return null;
			}
			byte[] array = ((entry.Count == num) ? null : inventoryItemRecord.State.ToArray());
			if (array != null)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - entry.Count);
			}
			list2.Add(new InventoryConsumption(inventoryItemRecord, array));
			continue;
			IL_033e:
			if (inventoryItemRecord.Sockets.Length != 0 || inventoryItemRecord.Auxiliary.Length != 0)
			{
				goto IL_0352;
			}
			num = BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6));
			goto IL_0373;
			IL_0352:
			return null;
		}
		byte[] response = SkillMaterialCn115.Reply(success: true, request.List, request.Entries);
		return store.UseOnce(character.AccountId, character.Id, key, identity, list2[0].Before, list2[0].Remaining, Array.Empty<InventoryGrant>(), response, null, null, null, 0L, list2.Skip(1).ToArray(), null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, 0)?.Response;
	}
}
