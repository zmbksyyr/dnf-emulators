using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class RaidResultCn115
{
	public const ushort Report = 588;

	public const ushort Movie = 651;

	public const ushort StopMovie = 586;

	public const int Size = 10;

	public static byte ParseMovie(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 || body[0] > 1)
		{
			throw new InvalidDataException("Invalid raid movie request");
		}
		return body[0];
	}

	public static byte[] Encode(bool success, sbyte phase, uint elapsed, ushort nativeWord, byte nativeByte, byte nativeFlag)
	{
		byte[] array = new byte[10]
		{
			(byte)(success ? 2 : 3),
			(byte)phase,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), elapsed);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), nativeWord);
		array[8] = nativeByte;
		array[9] = nativeFlag;
		return array;
	}
}
