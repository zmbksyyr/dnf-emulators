using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class BakalCampCn115
{
	public const ushort Move = 2074;

	public static int ParseMove(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid CN Bakal camp-move extent");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
		if ((num < 2 || num > 4) ? true : false)
		{
			throw new InvalidDataException("Invalid CN Bakal destination camp");
		}
		return num;
	}
}
