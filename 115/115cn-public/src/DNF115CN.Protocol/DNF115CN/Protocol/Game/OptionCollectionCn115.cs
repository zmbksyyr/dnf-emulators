using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class OptionCollectionCn115
{
	public sealed record Entry(int Part, ushort Option, uint Count);

	public sealed record ExtractRequest(uint Item, short Slot);

	public const ushort SnapshotOpCode = 2423;

	public const ushort ExtractOpCode = 2136;

	public const ushort ExchangeOpCode = 2137;

	public static ExtractRequest Extract(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8)
		{
			throw new InvalidDataException("Invalid option extraction extent");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		int num2 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4));
		bool flag = ((num > int.MaxValue || num == 0) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			bool flag3 = ((num2 < 0 || num2 > 32767) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new InvalidDataException("Invalid extraction source");
		}
		return new ExtractRequest(num, (short)num2);
	}

	public static Entry[] Exchange(ReadOnlySpan<byte> body)
	{
		if (body.Length != 384)
		{
			throw new InvalidDataException("Invalid option exchange extent");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(12));
		if ((num < 1 || num > 30) ? true : false)
		{
			throw new InvalidDataException("Invalid option exchange entries");
		}
		Entry[] array = new Entry[num];
		for (int i = 0; i < num; i++)
		{
			ReadOnlySpan<byte> source = body.Slice(16 + i * 12);
			int num2 = BinaryPrimitives.ReadInt32LittleEndian(source);
			int num3 = BinaryPrimitives.ReadInt32LittleEndian(source.Slice(4));
			int num4 = BinaryPrimitives.ReadInt32LittleEndian(source.Slice(8));
			bool flag = ((num2 < 14 || num2 > 25 || num2 == 24) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				bool flag3 = ((num3 <= 0 || num3 > 65535) ? true : false);
				flag2 = flag3;
			}
			if (flag2 || num4 <= 0)
			{
				throw new InvalidDataException("Invalid exchange entry");
			}
			array[i] = new Entry(num2, (ushort)num3, (uint)num4);
		}
		int num5 = BinaryPrimitives.ReadInt32LittleEndian(body);
		int num6 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4));
		int num7 = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8));
		bool flag4 = num5 == 26 && num6 == -1 && num7 == 0;
		if (array.Select((Entry e) => (Part: e.Part, Option: e.Option)).Distinct().Count() != num || (!flag4 && (num != 1 || num5 != array[0].Part || num6 != array[0].Option || num7 != array[0].Count || num7 == 0)))
		{
			throw new InvalidDataException("Inconsistent exchange selection");
		}
		return array;
	}

	public static byte[] Snapshot(IEnumerable<Entry> values)
	{
		Entry[] array = (from e in values
			orderby e.Part, e.Option
			select e).ToArray();
		if (array.Any((Entry e) =>
		{
			int part = e.Part;
			bool flag = ((part < 14 || part > 25 || part == 24) ? true : false);
			return flag || e.Option == 0 || e.Count > int.MaxValue;
		}) || array.Select((Entry e) => (Part: e.Part, Option: e.Option)).Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Invalid collection snapshot");
		}
		IGrouping<int, Entry>[] array2 = (from e in array
			group e by e.Part).ToArray();
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(array2.Length);
		IGrouping<int, Entry>[] array3 = array2;
		foreach (IGrouping<int, Entry> grouping in array3)
		{
			binaryWriter.Write(grouping.Key);
			binaryWriter.Write(grouping.Count());
			foreach (Entry item in grouping)
			{
				binaryWriter.Write((uint)item.Option);
				binaryWriter.Write(item.Count);
			}
		}
		return memoryStream.ToArray();
	}

	public static byte[] ExchangeSuccess(uint item, uint rewards, int entries)
	{
		byte[] array = new byte[13]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), item);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), rewards);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9), entries);
		return array;
	}
}
