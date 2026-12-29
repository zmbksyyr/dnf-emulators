using System;

namespace DNF115CN.Protocol.Game;

public static class ElevatorCn115
{
	public const ushort Notification = 254;

	public static byte[] Build(byte counter, byte state)
	{
		if (counter > 4 || state > 2)
		{
			throw new ArgumentOutOfRangeException();
		}
		return new byte[2] { counter, state };
	}
}
