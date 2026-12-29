using System;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class OdysseyIdentityCn115
{
	public static byte[] Roster(byte[] tail, bool active)
	{
		if (tail.Length != 93)
		{
			throw new ArgumentException("Invalid roster tail");
		}
		byte[] array = tail.ToArray();
		array[67] = (byte)(active ? 5u : 0u);
		return array;
	}

	public static byte[] Entity(byte[] tail, bool active)
	{
		if (tail.Length < 261)
		{
			throw new ArgumentException("Invalid entity tail");
		}
		int num = ((tail.Length == 261) ? 124 : (124 + CreatureWorldCn115.VariableOffset(tail)));
		byte[] array = tail.ToArray();
		array[num] = (byte)(active ? 5u : 0u);
		return array;
	}
}
