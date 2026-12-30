using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class RaidMapOrders
{
	public sealed record Snapshot(int Phase, RaidMapOrderCn115.Order[] Orders);

	private readonly Dictionary<(int Bank, int Slot), RaidMapOrderCn115.Order> orders = new Dictionary<(int, int), RaidMapOrderCn115.Order>();

	public int Phase { get; private set; } = -1;

	public RaidMapOrderCn115.Order[] Current => (from o in orders.Values
		orderby o.Operation, o.Slot
		select o).ToArray();

	public void Reset(int phase)
	{
		orders.Clear();
		Phase = phase;
	}

	public Snapshot Capture(int phase, bool active)
	{
		return new Snapshot(phase, (active && phase == Phase) ? Current : Array.Empty<RaidMapOrderCn115.Order>());
	}

	public static bool Valid(int raid, RaidMapOrderCn115.Order o)
	{
		int result2;
		int result3;
		int result4;
		int result;
		switch (raid)
		{
		case 6:
		{
			int operation = o.Operation;
			if ((uint)operation <= 1u)
			{
				int slot = o.Slot;
				if (slot >= 0 && slot < 8)
				{
					result2 = ((o.Operation == 1 || o.Target >= 0) ? 1 : 0);
					goto IL_006b;
				}
			}
			result2 = 0;
			goto IL_006b;
		}
		case 7:
		{
			int operation = o.Operation;
			if ((uint)operation <= 1u)
			{
				int slot = o.Slot;
				if (slot >= 0 && slot < 3)
				{
					result3 = ((o.Operation == 1 || o.Target >= 0) ? 1 : 0);
					goto IL_00b3;
				}
			}
			result3 = 0;
			goto IL_00b3;
		}
		case 8:
		{
			int operation = o.Operation;
			if ((uint)operation <= 1u)
			{
				int slot = o.Slot;
				if (slot >= 0 && slot < 3)
				{
					if (o.Operation != 1)
					{
						slot = o.Target;
						result4 = ((slot >= 0 && slot <= 54) ? 1 : 0);
					}
					else
					{
						result4 = 1;
					}
					goto IL_0105;
				}
			}
			result4 = 0;
			goto IL_0105;
		}
		case 11:
		{
			int operation = o.Operation;
			bool flag = operation >= 0 && operation <= 3;
			if (flag)
			{
				operation = o.Operation;
				int num;
				if ((operation != 0 && operation != 3) || 1 == 0)
				{
					int slot = o.Slot;
					num = ((slot >= 0 && slot <= 2 && (o.Operation == 2 || o.Target >= 0)) ? 1 : 0);
				}
				else
				{
					num = 1;
				}
				flag = (byte)num != 0;
			}
			return flag;
		}
		case 12:
		{
			int operation = o.Operation;
			if (operation >= 0 && operation <= 3)
			{
				operation = o.Slot;
				if (operation >= 0 && operation <= 2)
				{
					result = (((o.Operation & 1) != 0 || o.Target >= 0) ? 1 : 0);
					goto IL_01b3;
				}
			}
			result = 0;
			goto IL_01b3;
		}
		default:
			{
				return false;
			}
			IL_00b3:
			return (byte)result3 != 0;
			IL_006b:
			return (byte)result2 != 0;
			IL_0105:
			return (byte)result4 != 0;
			IL_01b3:
			return (byte)result != 0;
		}
	}

	public static bool Transient(int raid, RaidMapOrderCn115.Order o)
	{
		bool flag = raid == 11;
		if (flag)
		{
			int operation = o.Operation;
			bool flag2 = ((operation == 0 || operation == 3) ? true : false);
			flag = flag2;
		}
		return flag;
	}

	public static bool IsSet(int raid, RaidMapOrderCn115.Order o)
	{
		if (raid != 11)
		{
			return (o.Operation & 1) == 0;
		}
		return o.Operation == 1;
	}

	public static RaidMapOrderCn115.Order Remove(int raid, RaidMapOrderCn115.Order o)
	{
		return new RaidMapOrderCn115.Order((raid == 11) ? 2 : (o.Operation + 1), o.Slot, -1);
	}

	public bool Apply(int raid, int phase, RaidMapOrderCn115.Order o)
	{
		if (!Valid(raid, o))
		{
			return false;
		}
		if (Phase != phase)
		{
			Reset(phase);
		}
		if (Transient(raid, o))
		{
			return true;
		}
		(int, int Slot) key = ((raid == 12) ? (o.Operation / 2) : 0, Slot: o.Slot);
		if (!IsSet(raid, o))
		{
			orders.Remove(key);
			return true;
		}
		if ((raid == 8 || raid == 11) ? true : false)
		{
			(int, int)[] array = (from p in orders.Where(delegate(KeyValuePair<(int Bank, int Slot), RaidMapOrderCn115.Order> p)
				{
					(int, int) key3 = p.Key;
					(int, int) tuple = key;
					return (key3.Item1 != tuple.Item1 || key3.Item2 != tuple.Item2) && p.Value.Target == o.Target;
				})
				select p.Key).ToArray();
			foreach ((int, int) key2 in array)
			{
				orders.Remove(key2);
			}
		}
		orders[key] = o;
		return true;
	}

	public void Restore(int raid, int phase, Snapshot? saved)
	{
		Reset(phase);
		if ((object)saved == null)
		{
			return;
		}
		bool flag = (saved.Phase != phase && saved.Orders.Length != 0) || saved.Orders.Length > 16 || saved.Orders.Any((RaidMapOrderCn115.Order o2) => !Valid(raid, o2) || !IsSet(raid, o2)) || saved.Orders.Select((RaidMapOrderCn115.Order order) => ((raid == 12) ? (order.Operation / 2) : 0, Slot: order.Slot)).Distinct().Count() != saved.Orders.Length;
		if (!flag)
		{
			int num = raid;
			bool flag2 = ((num == 8 || num == 11) ? true : false);
			flag = flag2 && saved.Orders.Select((RaidMapOrderCn115.Order order) => order.Target).Distinct().Count() != saved.Orders.Length;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid raid map order checkpoint");
		}
		RaidMapOrderCn115.Order[] array = saved.Orders;
		foreach (RaidMapOrderCn115.Order o in array)
		{
			Apply(raid, phase, o);
		}
	}
}
