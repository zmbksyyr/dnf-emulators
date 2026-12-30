using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class RaidPotionCn115
{
	public const ushort Remaining = 2291;

	public static byte[] EncodeRemaining(int count)
	{
		if (count < 0)
		{
			throw new ArgumentOutOfRangeException("count");
		}
		byte[] array = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(array, count);
		return array;
	}
}
