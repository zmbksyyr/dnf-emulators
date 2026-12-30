using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class EquipmentInheritCn115
{
	public sealed record Item(byte Space, short Slot, uint Template);

	public sealed record Entry(int Index, Item A, Item B, ushort Flags, byte Variant, uint CostItem, int Extension);

	public sealed record Request(byte OpaquePrefix, byte Mode, Entry[] Entries, uint OpaqueTrailer);

	public sealed record ResultItem(int Index, Item Item);

	public const ushort OpCode = 1722;

	public const int RecordCount = 14;

	public const int RecordSize = 37;

	public const int SemanticSize = 524;

	public const int PaddedSize = 528;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 528 || body.Slice(524).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid CN inheritance batch extent");
		}
		List<Entry> list = new List<Entry>();
		for (int i = 0; i < 14; i++)
		{
			ReadOnlySpan<byte> source = body.Slice(2 + i * 37, 37);
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(2));
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(20));
			if (num != 0 || num2 != 0)
			{
				if (num == 0 || num2 == 0)
				{
					throw new InvalidDataException("Incomplete inheritance pair");
				}
				list.Add(new Entry(i, new Item(source[31], BinaryPrimitives.ReadInt16LittleEndian(source), num), new Item(source[32], BinaryPrimitives.ReadInt16LittleEndian(source.Slice(18)), num2), BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(24)), source[26], BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(27)), BinaryPrimitives.ReadInt32LittleEndian(source.Slice(33))));
			}
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Empty inheritance batch");
		}
		return new Request(body[0], body[1], list.ToArray(), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(520)));
	}

	public static byte[] Success(IReadOnlyList<ResultItem> rows, uint opaquePrefix = 0u, byte mode = 0)
	{
		int count = rows.Count;
		bool flag = ((count > 14 || count == 0) ? true : false);
		if (flag || rows.Select((ResultItem r) => r.Index).Distinct().Count() != rows.Count || rows.Any(delegate(ResultItem r)
		{
			int index = r.Index;
			bool flag2 = ((index < 0 || index >= 14) ? true : false);
			bool flag3 = flag2 || r.Item.Slot < 0;
			if (!flag3)
			{
				uint template = r.Item.Template;
				bool flag4 = ((template == 0 || template == uint.MaxValue) ? true : false);
				flag3 = flag4;
			}
			bool flag5 = flag3;
			if (!flag5)
			{
				byte space = r.Item.Space;
				bool flag4 = ((space == 0 || space == 3) ? true : false);
				flag5 = !flag4;
			}
			return flag5;
		}) || mode > 3)
		{
			throw new ArgumentException("Invalid inheritance result");
		}
		byte[] array = new byte[104];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), opaquePrefix);
		array[5] = mode;
		for (int num = 0; num < 14; num++)
		{
			Span<byte> destination = array.AsSpan(6 + num * 7, 7);
			BinaryPrimitives.WriteInt16LittleEndian(destination, -1);
			destination[6] = 50;
		}
		foreach (ResultItem row in rows)
		{
			Span<byte> destination2 = array.AsSpan(6 + row.Index * 7, 7);
			BinaryPrimitives.WriteInt16LittleEndian(destination2, row.Item.Slot);
			BinaryPrimitives.WriteUInt32LittleEndian(destination2.Slice(2), row.Item.Template);
			destination2[6] = row.Item.Space;
		}
		return array;
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
