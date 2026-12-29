using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Game.Protocol;

public static class Cn110ParadoxNativeEntryR1738
{
	public readonly record struct Request(int Region, int Row, int Column, byte Relic0 = 0, byte Relic1 = 0, byte Relic2 = 0);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body.Slice(12, body.Length - 12).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Paradox native entry expects 16-byte cipher block with zero tail padding");
		}
		if (body.Slice(7, 5).IndexOfAnyExcept((byte)0) < 0)
		{
			return new Request(body[1], body[2], body[3], body[4], body[5], body[6]);
		}
		int num = BinaryPrimitives.ReadInt32BigEndian(body);
		int num2 = BinaryPrimitives.ReadInt32BigEndian(body.Slice(4, 4));
		int region = BinaryPrimitives.ReadInt32BigEndian(body.Slice(8, 4));
		if (body[0] == 0 && body[1] == 0 && region >= 0 && region < 256)
		{
			if (num2 == 0 && body[2] < 5 && body[3] < 7)
			{
				return new Request(region, body[2], body[3], 0, 0, 0);
			}
			if (num >= 0 && num < 7 && num2 >= 0 && num2 < 5)
			{
				return new Request(region, num2, num, 0, 0, 0);
			}
		}
		return new Request(body[1], body[2], body[3], body[4], body[5], body[6]);
	}
}
