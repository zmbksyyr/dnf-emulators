using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class OptionGrowthCn115
{
	public sealed record Request(byte Space, short Slot, uint Item, int[] Counts);

	public const ushort OpCode = 2173;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 32)
		{
			throw new InvalidDataException("Invalid CN115 growth request extent");
		}
		int[] array = new int[4];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8 + 4 * i));
		}
		Request request = new Request(body[1], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), array);
		byte space = request.Space;
		bool flag = ((space == 0 || space == 3) ? true : false);
		bool flag2 = !flag || request.Slot < 0;
		if (!flag2)
		{
			uint item = request.Item;
			bool flag3 = ((item > int.MaxValue || item == 0) ? true : false);
			flag2 = flag3;
		}
		if (flag2 || array.Any((int n) => n < 0) || array.All((int n) => n == 0))
		{
			throw new InvalidDataException("Invalid CN115 growth target or stone counts");
		}
		return request;
	}

	public static byte[] Success(int outcome, byte completionFlag)
	{
		byte[] array = new byte[6] { 1, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), outcome);
		array[5] = completionFlag;
		return array;
	}

	public static byte[] Failure(ushort code)
	{
		return new byte[3]
		{
			0,
			(byte)code,
			(byte)(code >> 8)
		};
	}
}
