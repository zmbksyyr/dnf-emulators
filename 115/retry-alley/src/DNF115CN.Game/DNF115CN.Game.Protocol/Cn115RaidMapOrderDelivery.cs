using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal sealed class Cn115RaidMapOrderDelivery
{
	private readonly Dictionary<(int Bank, int Slot), RaidMapOrderCn115.Order> delivered = new Dictionary<(int, int), RaidMapOrderCn115.Order>();

	private int phase = -1;

	public async Task<bool> Publish(int raid, RaidMapOrders.Snapshot snapshot, Func<byte[], Task<bool>> send)
	{
		if (!RaidMapOrderCn115.Supports(raid))
		{
			return true;
		}
		Dictionary<(int, int Slot), RaidMapOrderCn115.Order> current = snapshot.Orders.ToDictionary((RaidMapOrderCn115.Order order2) => ((raid == 12) ? (order2.Operation / 2) : 0, Slot: order2.Slot));
		KeyValuePair<(int Bank, int Slot), RaidMapOrderCn115.Order>[] array = delivered.ToArray();
		RaidMapOrderCn115.Order value;
		foreach (KeyValuePair<(int, int), RaidMapOrderCn115.Order> keyValuePair in array)
		{
			keyValuePair.Deconstruct(out var key, out value);
			(int Bank, int Slot) key2 = key;
			RaidMapOrderCn115.Order order = value;
			if (phase != snapshot.Phase || !current.TryGetValue(key2, out var value2) || !(order == value2))
			{
				if (!(await send(RaidMapOrderCn115.Encode(raid, RaidMapOrders.Remove(raid, order)))))
				{
					return false;
				}
				delivered.Remove(key2);
			}
		}
		phase = snapshot.Phase;
		foreach (KeyValuePair<(int, int), RaidMapOrderCn115.Order> item in current)
		{
			item.Deconstruct(out var key3, out value);
			(int Bank, int Slot) key2 = key3;
			RaidMapOrderCn115.Order o = value;
			if (!delivered.TryGetValue(key2, out var value3) || !(value3 == o))
			{
				if (!(await send(RaidMapOrderCn115.Encode(raid, o))))
				{
					return false;
				}
				delivered[key2] = o;
			}
		}
		return true;
	}
}
