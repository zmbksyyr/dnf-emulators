using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class ImageCommunicationCn115
{
	public const ushort Command = 467;

	public static byte[] Success(int remainingGold, int reserved = 0)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(remainingGold, "remainingGold");
		byte[] obj = new byte[9] { 1, 0, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(1), reserved);
		BinaryPrimitives.WriteInt32LittleEndian(obj.AsSpan(5), remainingGold);
		return obj;
	}

	public static byte[] Failure()
	{
		return new byte[3] { 0, 19, 0 };
	}
}
