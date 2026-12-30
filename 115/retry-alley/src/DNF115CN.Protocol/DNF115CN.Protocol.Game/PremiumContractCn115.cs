using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class PremiumContractCn115
{
	public static byte[] Build(byte type, long remainingSeconds)
	{
		if (type == 0 || remainingSeconds < 0)
		{
			throw new ArgumentOutOfRangeException("type");
		}
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt16LittleEndian(array, 2);
		array[2] = type;
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(3), remainingSeconds);
		return array;
	}
}
