using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CeraPackageCn115
{
	public sealed record Choice(uint Item, byte Option);

	public sealed record Request(ushort Slot, IReadOnlyList<Choice> Choices);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 8)
		{
			throw new InvalidDataException("Truncated C510 request");
		}
		byte b = body[2];
		int num = 3 + b * 5;
		if (body.Length != (num + 7) / 8 * 8 || body.Slice(num).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid C510 choices or padding");
		}
		ushort num2 = BinaryPrimitives.ReadUInt16LittleEndian(body);
		if (num2 < 3 || num2 > 32767)
		{
			throw new InvalidDataException("Invalid C510 source slot");
		}
		List<Choice> list = new List<Choice>();
		for (int i = 3; i < num; i += 5)
		{
			uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(i));
			if ((num3 == 0 || num3 == uint.MaxValue) ? true : false)
			{
				throw new InvalidDataException("Invalid C510 item choice");
			}
			list.Add(new Choice(num3, body[i + 4]));
		}
		return new Request(num2, list);
	}
}
