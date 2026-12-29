using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn115SealedItemCapacity
{
	public static bool Fits(Cn115ShopInventory delivery, Cn115BootstrapOptions options, IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<PvfBoosterTable.Candidate[]> groups, int draws, int? avatarLastSlot = null)
	{
		if ((draws < 1 || draws > 100) ? true : false)
		{
			throw new InvalidDataException("Invalid sealed-item draw count");
		}
		return Fits(delivery, stored, groups.Select((PvfBoosterTable.Candidate[] g) => new PvfBoosterTable.Group(draws, g)).ToArray(), avatarLastSlot);
	}

	public static bool Fits(Cn115ShopInventory delivery, IReadOnlyList<InventoryItemRecord> stored, IReadOnlyList<PvfBoosterTable.Group> groups, int? avatarLastSlot = null)
	{
		if (groups.Any((PvfBoosterTable.Group g) =>
		{
			int draws = g.Draws;
			return (draws < 1 || draws > 100) ? true : false;
		}) || groups.Sum((PvfBoosterTable.Group g) => g.Draws) > 1024)
		{
			throw new InvalidDataException("Invalid sealed-item draw count");
		}
		Dictionary<Cn115ShopInventory.SlotRange, List<PvfBoosterTable.Group>> dictionary = new Dictionary<Cn115ShopInventory.SlotRange, List<PvfBoosterTable.Group>>();
		foreach (PvfBoosterTable.Group group in groups)
		{
			foreach (IGrouping<Cn115ShopInventory.SlotRange, PvfBoosterTable.Candidate> item2 in from c in @group.Candidates
				group c by delivery.Destination(c.Item, avatarLastSlot))
			{
				if (!dictionary.TryGetValue(item2.Key, out var value))
				{
					dictionary.Add(item2.Key, value = new List<PvfBoosterTable.Group>());
				}
				value.Add(new PvfBoosterTable.Group(group.Draws, item2.ToArray()));
			}
		}
		foreach (KeyValuePair<Cn115ShopInventory.SlotRange, List<PvfBoosterTable.Group>> item3 in dictionary)
		{
			var (range, source) = item3;
			int num = source.Sum((PvfBoosterTable.Group g) => g.Draws);
			int[] array = new int[num + 1];
			foreach (IGrouping<uint, PvfBoosterTable.Candidate> item in from c in source.SelectMany((PvfBoosterTable.Group g) => g.Candidates)
				group c by c.Item)
			{
				uint num2 = item.Max((PvfBoosterTable.Candidate c) => c.Quantity);
				int num3 = source.Where((PvfBoosterTable.Group g) => g.Candidates.Any((PvfBoosterTable.Candidate c) => c.Item == item.Key)).Sum((PvfBoosterTable.Group g) => g.Draws);
				int[] array2 = new int[num3 + 1];
				for (int num4 = 1; num4 <= num3; num4++)
				{
					Cn115StackGrantPlanner.Plan plan = delivery.Plan(stored, new _003C_003Ez__ReadOnlySingleElementList<(uint, uint)>((item.Key, checked(num2 * (uint)num4))), avatarLastSlot: avatarLastSlot);
					if ((object)plan == null)
					{
						return false;
					}
					array2[num4] = plan.NewItems.Count((CashShopDelivery i) => i.Address.Space == range.Space && i.Address.Slot >= range.First && i.Address.Slot <= range.Last);
				}
				int[] array3 = array.ToArray();
				for (int num5 = 1; num5 <= num; num5++)
				{
					for (int num6 = 1; num6 <= Math.Min(num5, num3); num6++)
					{
						array3[num5] = Math.Max(array3[num5], array[num5 - num6] + array2[num6]);
					}
				}
				array = array3;
			}
			if (array[num] > range.Last - range.First + 1 - Enumerable.Count(stored, (InventoryItemRecord i) => i.Address.Space == range.Space && i.Address.Slot >= range.First && i.Address.Slot <= range.Last))
			{
				return false;
			}
		}
		return true;
	}
}
