using System;

namespace DNF115CN.Game.Protocol;

public static class Cn115CreatureSlots
{
	public static (int First, int Last)? Range(string type, int configuredLast)
	{
		switch (type)
		{
		case "[creature]":
			return (0, Math.Min(319, configuredLast));
		case "[artifact red]":
		case "[artifact blue]":
		case "[artifact green]":
			return (320, Math.Min(375, configuredLast));
		default:
			return null;
		}
	}

	public static bool Contains(string type, int slot, int configuredLast)
	{
		(int, int)? tuple = Range(type, configuredLast);
		if (tuple.HasValue)
		{
			(int, int) valueOrDefault = tuple.GetValueOrDefault();
			if (slot >= valueOrDefault.Item1)
			{
				return slot <= valueOrDefault.Item2;
			}
		}
		return false;
	}
}
