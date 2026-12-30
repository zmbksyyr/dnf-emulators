using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115StackableMovement(SqliteInventoryStore store, Cn115ShopInventory delivery, Cn115BootstrapOptions options)
{
	// Five fixed pages: 32 available slots + three optional rows of eight.
	// The server must honor the character's tier on both stack and equipment moves.
	internal static bool IsLockedPageSlot(SqliteInventoryStore inventory, CharacterRecord owner, ItemAddress address)
	{
		if (address.Space != 0 || address.Slot is < 9 or > 288) return false;
		int offset = (address.Slot - 9) % 56;
		return offset >= 32 && offset >= 32 + inventory.Expansion(owner.AccountId, owner.Id);
	}

	public byte[]? Move(CharacterRecord character, ItemMoveCn115.Request move, string key, byte[] requestIdentity, byte[] response)
	{
		InventoryUseResult inventoryUseResult = store.FindUse(character.AccountId, character.Id, key, requestIdentity);
		if ((object)inventoryUseResult != null)
		{
			return inventoryUseResult.Response;
		}
		byte bag = move.Bag;
		bool flag = ((bag == 0 || bag == 7 || bag == 48) ? true : false);
		if (!flag || move.OtherBag != move.Bag || move.AppearanceFlag != 0 || move.Slot == move.OtherSlot)
		{
			return null;
		}
		IReadOnlyList<InventoryItemRecord> source = store.List(character.AccountId, character.Id);
		InventoryItemRecord source2 = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(move.Bag, move.Slot));
		InventoryItemRecord inventoryItemRecord = source.SingleOrDefault((InventoryItemRecord i) => i.Address == new ItemAddress(move.OtherBag, move.OtherSlot));
		if ((inventoryItemRecord == null && IsLockedPageSlot(store, character, new ItemAddress(move.OtherBag, move.OtherSlot)))
			|| (source2 == null && IsLockedPageSlot(store, character, new ItemAddress(move.Bag, move.Slot)))) return null;
		if (move.Count == 0 || ((object)inventoryItemRecord != null && inventoryItemRecord.Item != source2?.Item))
		{
			if (move.Count != 0 && ((object)source2 == null || source2.State.Length != 212 || move.Count != BinaryPrimitives.ReadUInt32LittleEndian(source2.State.AsSpan(6))))
			{
				return null;
			}
			if (!store.Swap(character.AccountId, character.Id, new ItemAddress(move.Bag, move.Slot), move.Item, new ItemAddress(move.OtherBag, move.OtherSlot), move.OtherItem, delegate(InventoryItemRecord item, ItemAddress address)
			{
				if (item.State.Length == 212)
				{
					PvfContentRecord pvfContentRecord2 = delivery.Stackable(item.Item);
					if ((object)pvfContentRecord2 != null && (move.Count == 0 || item.Address != source2.Address || move.Count == BinaryPrimitives.ReadUInt32LittleEndian(item.State.AsSpan(6))) && Cn115StackableSlots.Space(PvfStackableInventoryRules.Read(pvfContentRecord2)) == address.Space)
					{
						return Cn115StackableSlots.CanPlace(PvfStackableInventoryRules.Read(pvfContentRecord2), address.Slot, options);
					}
				}
				return false;
			}, key, requestIdentity, response))
			{
				return null;
			}
			return response;
		}
		if ((object)source2 != null && source2.Item == move.Item && (inventoryItemRecord?.Item ?? 0) == move.OtherItem && source2.State.Length == 212 && source2.Sockets.Length == 0 && source2.Auxiliary.Length == 0)
		{
			PvfContentRecord pvfContentRecord = delivery.Stackable(source2.Item);
			if ((object)pvfContentRecord != null)
			{
				PvfStackableInventoryRules.Rule rule = PvfStackableInventoryRules.Read(pvfContentRecord);
				if (Cn115StackableSlots.Space(rule) != move.Bag || !CanPlace(rule, move.Slot) || !CanPlace(rule, move.OtherSlot))
				{
					return null;
				}
				uint num = BinaryPrimitives.ReadUInt32LittleEndian(source2.State.AsSpan(6));
				if (move.Count > num)
				{
					return null;
				}
				byte[] array = ((move.Count == num) ? null : source2.State.ToArray());
				if (array != null)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num - move.Count);
				}
				uint num2 = rule.StackLimit ?? options.ShopDefaultStackLimit;
				List<InventoryGrant> list = new List<InventoryGrant>();
				List<InventoryStackUpdate> list2 = new List<InventoryStackUpdate>();
				if ((object)inventoryItemRecord == null)
				{
					if (move.Count > num2)
					{
						return null;
					}
					byte[] array2 = source2.State.ToArray();
					BinaryPrimitives.WriteInt16LittleEndian(array2, move.OtherSlot);
					BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), move.Count);
					list.Add(new InventoryGrant(source2.Item, new ItemAddress(move.OtherBag, move.OtherSlot), array2));
				}
				else
				{
					if (inventoryItemRecord.Item != source2.Item || inventoryItemRecord.State.Length != 212 || inventoryItemRecord.Sockets.Length != 0 || inventoryItemRecord.Auxiliary.Length != 0)
					{
						return null;
					}
					if (!((ReadOnlySpan<byte>)source2.State.AsSpan(2, 4)).SequenceEqual((ReadOnlySpan<byte>)inventoryItemRecord.State.AsSpan(2, 4)) || !((ReadOnlySpan<byte>)source2.State.AsSpan(10)).SequenceEqual((ReadOnlySpan<byte>)inventoryItemRecord.State.AsSpan(10)))
					{
						return null;
					}
					uint num3 = checked(BinaryPrimitives.ReadUInt32LittleEndian(inventoryItemRecord.State.AsSpan(6)) + move.Count);
					if (num3 > num2)
					{
						return null;
					}
					byte[] array3 = inventoryItemRecord.State.ToArray();
					BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(6), num3);
					list2.Add(new InventoryStackUpdate(inventoryItemRecord, array3));
				}
				return store.UseOnce(character.AccountId, character.Id, key, requestIdentity, source2, array, list, response, list2, null, null, 0L, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, 0)?.Response;
			}
		}
		return null;
	}

	private bool CanPlace(PvfStackableInventoryRules.Rule rules, short slot)
	{
		return Cn115StackableSlots.CanPlace(rules, slot, options);
	}
}
