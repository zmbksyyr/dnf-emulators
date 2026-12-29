using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class EmblemUpgradeCn115
{
	public sealed record Request(byte Opaque, uint Mode, uint Slot, uint Item, uint MaterialSlot, uint Material, uint SecondSlot, uint SecondItem);

	public const ushort OpCode = 2409;

	public const ushort ProgressNotification = 2909;

	public static Request Parse(ReadOnlySpan<byte> bytes)
	{
		if (bytes.Length != 32 || bytes.Slice(29).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid emblem upgrade frame");
		}
		Request request = new Request(bytes[0], BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(5)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(9)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(13)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(17)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(21)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(25)));
		bool flag = request.Mode > 1 || (long)request.Slot > 32767L || (long)request.MaterialSlot > 32767L;
		if (!flag)
		{
			uint item = request.Item;
			bool flag2 = ((item > int.MaxValue || item == 0) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			uint item = request.Material;
			bool flag2 = ((item > int.MaxValue || item == 0) ? true : false);
			flag3 = flag2;
		}
		bool flag4 = flag3;
		if (!flag4)
		{
			bool flag2 = request.Mode == 1;
			if (flag2)
			{
				bool flag5 = (long)request.SecondSlot > 32767L;
				if (!flag5)
				{
					uint item = request.SecondItem;
					bool flag6 = ((item > int.MaxValue || item == 0) ? true : false);
					flag5 = flag6;
				}
				flag2 = flag5;
			}
			flag4 = flag2;
		}
		if (flag4)
		{
			throw new InvalidDataException("Invalid emblem upgrade fields");
		}
		return request;
	}

	public static byte[] Success(bool upgraded, uint item)
	{
		if ((item > int.MaxValue || item == 0) ? true : false)
		{
			throw new ArgumentOutOfRangeException("item");
		}
		byte[] array = new byte[16]
		{
			1,
			0,
			0,
			0,
			0,
			upgraded ? ((byte)1) : ((byte)0),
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
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), item);
		return array;
	}

	public static byte[] Failure(ushort code)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}

	public static byte[] Progress(IReadOnlyList<(uint Grade, uint Points)> values)
	{
		if (values.Count != 3 || values.Select(((uint Grade, uint Points) v) => v.Grade).Distinct().Count() != 3 || values.Any(((uint Grade, uint Points) v) => v.Grade == 0))
		{
			throw new ArgumentException("Invalid emblem progress vector");
		}
		byte[] array = new byte[24];
		for (int num = 0; num < 3; num++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num * 8), values[num].Grade);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num * 8 + 4), values[num].Points);
		}
		return array;
	}
}
