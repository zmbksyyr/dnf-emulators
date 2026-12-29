using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115StackGrantPlanner
{
	public sealed record Grant(uint Item, uint Count, byte Space, short FirstSlot, short LastSlot, uint StackLimit, byte[] State, short TopUpFirst = 0, short TopUpLast = -1, bool CreateInTopUpRange = false);

	public sealed record Plan(CashShopDelivery[] NewItems, InventoryStackUpdate[] Updates);

	public static Plan? Build(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<Grant> grants)
		=> Build(stored, grants, frozenGround: false);

	internal static Plan? Build(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<Grant> grants, bool frozenGround)
	{
		if (grants.Count > 1024)
		{
			throw new ArgumentException("Excessive grant count");
		}
		Dictionary<ItemAddress, InventoryItemRecord> occupied = stored.ToDictionary((InventoryItemRecord i) => i.Address);
		Dictionary<long, InventoryStackUpdate> updates = new Dictionary<long, InventoryStackUpdate>();
		Dictionary<ItemAddress, CashShopDelivery> inserted = new Dictionary<ItemAddress, CashShopDelivery>();
		foreach (Grant grant2 in grants)
		{
			Grant grant = grant2;
			uint item = grant.Item;
			bool flag = ((item == 0 || item == uint.MaxValue) ? true : false);
			if (flag || grant.Count == 0 || grant.StackLimit == 0 || grant.FirstSlot < 0 || grant.LastSlot < grant.FirstSlot || grant.TopUpFirst < 0 || (grant.CreateInTopUpRange && grant.TopUpLast < grant.TopUpFirst) || grant.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(grant.State.AsSpan(2)) != grant.Item)
			{
				throw new ArgumentException("Invalid resolved stack grant");
			}
			uint remaining = grant.Count;
			for (int num = grant.TopUpFirst; num <= grant.TopUpLast; num++)
			{
				if (remaining == 0)
				{
					break;
				}
				TopUp(num);
			}
			if (grant.CreateInTopUpRange)
				Cn110StackPlacement.AllocateRange(grant.TopUpFirst, grant.TopUpLast, grant, occupied, inserted, ref remaining);
			for (int num2 = grant.FirstSlot; num2 <= grant.LastSlot; num2++)
			{
				if (remaining == 0)
				{
					break;
				}
				TopUp(num2);
			}
			Cn110StackPlacement.AllocateRange(grant.FirstSlot, grant.LastSlot, grant, occupied, inserted, ref remaining);
			if (remaining != 0)
			{
				return null;
			}
			void TopUp(int index)
			{
				ItemAddress key = new ItemAddress(grant.Space, (short)index);
				InventoryItemRecord value = null;
				byte[] array2 = null;
				if (inserted.TryGetValue(key, out CashShopDelivery value2))
				{
					array2 = value2.State;
				}
				else if (occupied.TryGetValue(key, out value))
				{
					if (value.Sockets.Length != 0 || value.Auxiliary.Length != 0 || value.Fusion != null || value.AvatarSuffix != 0)
					{
						return;
					}
					array2 = (updates.TryGetValue(value.Instance, out InventoryStackUpdate value3) ? value3.After : value.State);
				}
				if (array2 != null && SameStack(array2, grant.State, frozenGround))
				{
					uint num5 = BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(6));
					if (num5 < grant.StackLimit)
					{
						uint num6 = Math.Min(remaining, grant.StackLimit - num5);
						byte[] array3 = array2.ToArray();
						BinaryPrimitives.WriteUInt32LittleEndian(array3.AsSpan(6), num5 + num6);
						remaining -= num6;
						if ((object)value != null)
						{
							updates[value.Instance] = new InventoryStackUpdate(value, array3);
						}
						else
						{
							inserted[key] = value2 with
							{
								State = array3
							};
						}
					}
				}
			}
		}
		return new Plan(inserted.Values.ToArray(), updates.Values.ToArray());
	}

	private static bool SameStack(byte[] left, byte[] right, bool frozenGround)
	{
		if (left.Length == 212 && right.Length == 212 && ((ReadOnlySpan<byte>)left.AsSpan(2, 4)).SequenceEqual((ReadOnlySpan<byte>)right.AsSpan(2, 4)))
		{
			// Match the frozen drop validators: only slot and quantity can differ.
			return frozenGround ? left.AsSpan(10).SequenceEqual(right.AsSpan(10)) : Cn110StackCompatibility.State(left, right);
		}
		return false;
	}
}
