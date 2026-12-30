using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class TownTeleportCn115
{
	public const ushort Command = 2262;
	public const ushort EffectNotification = 365;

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
		byte[] obj = new byte[16]
		{
			action, 1, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(2), actor);
		BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(4), cosmetic);
		return obj;
	}
}
