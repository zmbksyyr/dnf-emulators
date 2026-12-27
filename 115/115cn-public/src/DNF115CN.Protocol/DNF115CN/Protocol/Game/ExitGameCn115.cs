using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class ExitGameCn115
{
	public const ushort OpCode = 3;

	public const int BlockSize = 16;

	public static byte ParseDestination(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body[0] > 1 || body.Slice(1).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid 115CN exit destination or padding");
		}
		return body[0];
	}

	public static byte[] Success(uint replyValue)
	{
		byte[] array = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), replyValue);
		return array;
	}
}
