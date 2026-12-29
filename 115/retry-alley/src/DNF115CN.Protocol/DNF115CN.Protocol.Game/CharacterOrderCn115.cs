using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CharacterOrderCn115
{
	public sealed record Request(bool Swap, bool Before, bool SourceFixed, uint Source, bool TargetFixed, uint Target);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body[0] > 1)
		{
			throw new InvalidDataException("Invalid character order request");
		}
		bool num = body[0] == 1;
		int num2 = (num ? 1 : 2);
		if ((!num && body[1] > 1) || body[num2] > 1 || body[num2 + 5] > 1 || body.Slice(num2 + 10).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid character order fields or padding");
		}
		return new Request(num, !num && body[1] == 1, body[num2] == 1, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num2 + 1)), body[num2 + 5] == 1, BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num2 + 6)));
	}

	public static byte[] Reply(bool success)
	{
		if (success)
		{
			return new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
		}
		return new byte[8] { 0, 19, 0, 0, 0, 0, 0, 0 };
	}

	public static byte[] Roster(ReadOnlySpan<byte> tail, byte fixedSlot)
	{
		if (tail.Length != 93)
		{
			throw new ArgumentException("Invalid roster tail");
		}
		byte[] array = tail.ToArray();
		array[65] = fixedSlot;
		return array;
	}
}
