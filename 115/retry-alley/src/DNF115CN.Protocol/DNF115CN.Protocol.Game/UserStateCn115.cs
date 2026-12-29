using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class UserStateCn115
{
	public static byte[] Town(ushort actor)
	{
		byte[] obj = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(1), actor);
		return obj;
	}

	public static byte[] Scene(ushort actor)
	{
		byte[] array = Town(actor);
		array[3] = 1;
		return array;
	}
}
