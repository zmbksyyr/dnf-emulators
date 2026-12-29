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
		array[67] = (byte)(active ? 5 : 0);
		return array;
	}

	public static byte[] Entity(byte[] tail, bool active)
	{
		if (tail.Length != 261)
		{
			throw new ArgumentException("Invalid entity tail");
		}
		byte[] array = tail.ToArray();
		array[124] = (byte)(active ? 5 : 0);
		return array;
	}
}
