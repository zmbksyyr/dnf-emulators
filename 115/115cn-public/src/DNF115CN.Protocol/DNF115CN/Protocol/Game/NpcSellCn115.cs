using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class NpcSellCn115
{
	public sealed record Row(byte Space, ushort Slot, uint Count, uint Context = 0u);

	public sealed record Request(uint Npc, uint Shop, Row[] Rows);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 24 || body.Length % 8 != 0 || body[8] == 0)
		{
			throw new InvalidDataException("Invalid sale header");
		}
		int num = 9 + body[8] * 11;
		int num2 = (num + 7) / 8 * 8;
		if ((body.Length != num2 && (num != num2 || body.Length != num + 8)) || body.Slice(num).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid sale trailer");
		}
		Row[] array = new Row[body[8]];
		HashSet<(byte, ushort)> hashSet = new HashSet<(byte, ushort)>();
		for (int i = 0; i < array.Length; i++)
		{
			int num3 = 9 + i * 11;
			Row row = new Row(body[num3], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(num3 + 1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num3 + 3)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num3 + 7)));
			if (row.Count == 0 || row.Slot > 32767 || !hashSet.Add((row.Space, row.Slot)))
			{
				throw new InvalidDataException("Invalid or duplicate sale slot");
			}
			array[i] = row;
		}
		return new Request(BinaryPrimitives.ReadUInt32LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), array);
	}

	public static byte[] Success(uint gold, IReadOnlyList<Row> remaining)
	{
		int count = remaining.Count;
		if ((count > 255 || count == 0) ? true : false)
		{
			throw new ArgumentOutOfRangeException("remaining");
		}
		byte[] array = new byte[(9 + remaining.Count * 7 + 7) / 8 * 8];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), gold);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), (uint)remaining.Count);
		for (int i = 0; i < remaining.Count; i++)
		{
			int num = 9 + i * 7;
			array[num] = remaining[i].Space;
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 1), remaining[i].Slot);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 3), remaining[i].Count);
		}
		return array;
	}
}
