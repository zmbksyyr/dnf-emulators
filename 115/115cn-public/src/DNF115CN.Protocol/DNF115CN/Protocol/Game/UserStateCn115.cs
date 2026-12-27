using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class UserStateCn115
{
	public static byte[] Town(ushort actor)
	{
		byte[] array = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), actor);
		return array;
	}

	public static byte[] Scene(ushort actor)
	{
		byte[] array = Town(actor);
		array[3] = 1;
		return array;
	}
}
