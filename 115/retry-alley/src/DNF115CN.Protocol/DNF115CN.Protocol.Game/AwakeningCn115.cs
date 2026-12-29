using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class AwakeningCn115
{
	public const ushort OpCode = 2177;

	public static byte ParseTarget(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 || body.Slice(5).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid awakening request length or padding");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
		if ((num < 1 || num > 3) ? true : false)
		{
			throw new InvalidDataException("Invalid awakening target");
		}
		return (byte)num;
	}

	public static byte[] Success()
	{
		return new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
	}

	public static byte PackGrowth(byte growth, byte awakening)
	{
		if (growth > 15 || awakening > 3)
		{
			throw new ArgumentOutOfRangeException("growth");
		}
		return (byte)(growth | (awakening << 4));
	}
}
