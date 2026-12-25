using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class TownTeleportCn115
{
	public static byte[] Depart(ushort actor, uint cosmetic)
	{
		return Effect(4, actor, cosmetic);
	}

	public static byte[] Arrive(ushort actor, uint cosmetic)
	{
		return Effect(5, actor, cosmetic);
	}

	public static byte[] Accepted()
	{
		return new byte[1] { 1 };
	}

	private static byte[] Effect(byte action, ushort actor, uint cosmetic)
	{
		byte[] array = new byte[16]
		{
			action, 1, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), actor);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), cosmetic);
		return array;
	}
}
