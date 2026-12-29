using System;
using System.Buffers.Binary;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

internal static class Cn115GroundPickupValidation
{
	public static bool Matches(byte[] core, Cn115Inventory.GroundPickup grant, short slot)
	{
		uint item = BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(2));
		Cn115StackGrantPlanner.Plan plan = grant.Plan;
		if (slot != grant.Slot || plan.NewItems.Length + plan.Updates.Length == 0 || (!plan.NewItems.Any((CashShopDelivery d) => d.Address.Slot == slot) && !plan.Updates.Any((InventoryStackUpdate u) => u.Before.Address.Slot == slot)) || plan.NewItems.Any(delegate(CashShopDelivery d)
		{
			if (d.Item == item && SameInstance(d.State) && d.Sockets.Length == 0 && d.Auxiliary.Length == 0)
			{
				byte[] fusion = d.Fusion;
				if (fusion != null)
				{
					return fusion.Length > 0;
				}
				return false;
			}
			return true;
		}) || plan.Updates.Any((InventoryStackUpdate u) => u.Before.Item != item || !SameInstance(u.Before.State) || !SameInstance(u.After) || u.Before.Sockets.Length != 0 || u.Before.Auxiliary.Length != 0))
		{
			return false;
		}
		long num = plan.NewItems.Sum((CashShopDelivery d) => BinaryPrimitives.ReadUInt32LittleEndian(d.State.AsSpan(6)));
		InventoryStackUpdate[] updates = plan.Updates;
		foreach (InventoryStackUpdate inventoryStackUpdate in updates)
		{
			long num3 = (long)BinaryPrimitives.ReadUInt32LittleEndian(inventoryStackUpdate.After.AsSpan(6)) - (long)BinaryPrimitives.ReadUInt32LittleEndian(inventoryStackUpdate.Before.State.AsSpan(6));
			if (num3 <= 0)
			{
				return false;
			}
			num += num3;
		}
		uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(core.AsSpan(6));
		if (num4 != 0)
		{
			return num == num4;
		}
		if (plan.Updates.Length == 0 && plan.NewItems.Length == 1)
		{
			return num == 0;
		}
		return false;
		bool SameInstance(byte[] state)
		{
			if (state.Length == 212 && ((ReadOnlySpan<byte>)state.AsSpan(2, 4)).SequenceEqual((ReadOnlySpan<byte>)core.AsSpan(2, 4)))
			{
				return ((ReadOnlySpan<byte>)state.AsSpan(10)).SequenceEqual((ReadOnlySpan<byte>)core.AsSpan(10));
			}
			return false;
		}
	}
}
