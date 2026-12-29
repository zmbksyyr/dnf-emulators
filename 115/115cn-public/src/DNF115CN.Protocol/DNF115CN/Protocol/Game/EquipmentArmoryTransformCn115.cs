using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class EquipmentArmoryTransformCn115
{
	public sealed record Choice(short EquipmentSlot, byte Space, short Slot, uint Item);

	public sealed record Request(int MaterialGroup, Choice[] Items, byte SingleWindow, int Count, byte AlternateWindow, uint Window);

	public const ushort OpCode = 2260;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 120)
		{
			throw new InvalidDataException("Invalid armory transform length");
		}
		List<Choice> list = new List<Choice>();
		for (short num = 0; num < 14; num++)
		{
			ReadOnlySpan<byte> readOnlySpan = body.Slice(5 + num * 7, 7);
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(readOnlySpan.Slice(3));
			if (num2 != uint.MaxValue)
			{
				short num3 = BinaryPrimitives.ReadInt16LittleEndian(readOnlySpan.Slice(1));
				bool flag = ((num == 1 || num == 12) ? true : false);
				bool flag2 = flag;
				if (!flag2)
				{
					bool flag3 = ((num2 > int.MaxValue || num2 == 0) ? true : false);
					flag2 = flag3;
				}
				bool flag4 = flag2;
				if (!flag4)
				{
					byte b = readOnlySpan[0];
					bool flag3 = ((b == 0 || b == 3 || b == 36) ? true : false);
					flag4 = !flag3;
				}
				if (flag4 || num3 < 0)
				{
					throw new InvalidDataException("Invalid armory transform source");
				}
				list.Add(new Choice((short)(12 + num), readOnlySpan[0], num3, num2));
			}
		}
		int num4 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(104));
		if (list.Count == 0 || (num4 <= 0 && list.Any(c => c.Space == 36)) || (from c in list
			where c.Space != 36
			select (Space: c.Space, Slot: c.Slot)).Distinct().Count() != Enumerable.Count(list, (Choice c) => c.Space != 36))
		{
			throw new InvalidDataException("Empty or duplicated armory transform");
		}
		return new Request(BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), list.ToArray(), body[103], num4, body[108], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(109)));
	}

	public static byte[] Result(bool success, ushort error, Request? request, uint opaque = 0u)
	{
		byte[] array = new byte[16]
		{
			success ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0
		};
		int num = (success ? 1 : 3);
		if (!success)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), opaque);
		array[num + 4] = request?.AlternateWindow ?? 0;
		array[num + 5] = request?.SingleWindow ?? 0;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 6), request?.Window ?? 0);
		return array;
	}
}
