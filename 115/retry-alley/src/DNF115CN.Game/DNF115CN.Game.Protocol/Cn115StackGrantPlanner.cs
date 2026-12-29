using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115StackGrantPlanner
{
	public sealed record Grant(uint Item, uint Count, byte Space, short FirstSlot, short LastSlot, uint StackLimit, byte[] State, short TopUpFirst = 0, short TopUpLast = -1);

	public sealed record Plan(CashShopDelivery[] NewItems, InventoryStackUpdate[] Updates);

	public static Plan? Build(IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<Grant> grants)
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
			if (flag || grant.Count == 0 || grant.StackLimit == 0 || grant.FirstSlot < 0 || grant.LastSlot < grant.FirstSlot || grant.TopUpFirst < 0 || grant.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(grant.State.AsSpan(2)) != grant.Item)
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
			for (int num2 = grant.FirstSlot; num2 <= grant.LastSlot; num2++)
			{
				if (remaining == 0)
				{
					break;
				}
				TopUp(num2);
			}
			for (int num3 = grant.FirstSlot; num3 <= grant.LastSlot; num3++)
			{
				if (remaining == 0)
				{
					break;
				}
				ItemAddress itemAddress = new ItemAddress(grant.Space, (short)num3);
				if (!occupied.ContainsKey(itemAddress) && !inserted.ContainsKey(itemAddress))
				{
					uint num4 = Math.Min(remaining, grant.StackLimit);
					byte[] array = grant.State.ToArray();
					BinaryPrimitives.WriteInt16LittleEndian(array, (short)num3);
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), num4);
					inserted.Add(itemAddress, new CashShopDelivery(grant.Item, itemAddress, array, Array.Empty<byte>(), Array.Empty<byte>()));
					remaining -= num4;
				}
			}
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
					if (value.Sockets.Length != 0 || value.Auxiliary.Length != 0)
					{
						return;
					}
					array2 = (updates.TryGetValue(value.Instance, out InventoryStackUpdate value3) ? value3.After : value.State);
				}
				if (array2 != null && SameStack(array2, grant.State))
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

	private static bool SameStack(byte[] left, byte[] right)
	{
		if (left.Length == 212 && right.Length == 212 && ((ReadOnlySpan<byte>)left.AsSpan(2, 4)).SequenceEqual((ReadOnlySpan<byte>)right.AsSpan(2, 4)))
		{
			return ((ReadOnlySpan<byte>)left.AsSpan(10)).SequenceEqual((ReadOnlySpan<byte>)right.AsSpan(10));
		}
		return false;
	}
}
