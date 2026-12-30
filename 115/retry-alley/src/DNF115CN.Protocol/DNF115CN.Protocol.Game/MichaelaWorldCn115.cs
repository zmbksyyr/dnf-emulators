using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class MichaelaWorldCn115
{
	public sealed record Layout(int RecordBytes, int? FixedCount, uint ReaderRva);

	public sealed record Snapshot(byte[][] Records, int ConsumedBytes);

	public sealed record Location(int Index, int Dungeon, int NativeState, long Cell12, int Cell20, byte Cell24)
	{
		public byte[] Encode()
		{
			byte[] array = new byte[25];
			BinaryPrimitives.WriteInt32LittleEndian(array, Index);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), Dungeon);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), NativeState);
			BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(12), Cell12);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(20), Cell20);
			array[24] = Cell24;
			return array;
		}

		public static Location Decode(ReadOnlySpan<byte> data)
		{
			if (data.Length != 25)
			{
				throw Bad("Wrong location width");
			}
			return new Location(BinaryPrimitives.ReadInt32LittleEndian(data), BinaryPrimitives.ReadInt32LittleEndian(data.Slice(4)), BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8)), BinaryPrimitives.ReadInt64LittleEndian(data.Slice(12)), BinaryPrimitives.ReadInt32LittleEndian(data.Slice(20)), data[24]);
		}
	}

	public const ushort Locations = 2944;

	public const ushort Parties = 2945;

	public const ushort Members = 2946;

	public const ushort Objects = 2947;

	public const ushort Timers = 2948;

	public const ushort NativeState = 2949;

	public const ushort Score = 2950;

	public const ushort Ranking = 2951;

	public const ushort Actor = 2952;

	public static Layout LayoutFor(ushort notification)
	{
		return notification switch
		{
			2944 => new Layout(25, null, 98548832u), 
			2945 => new Layout(24, null, 98549152u), 
			2946 => new Layout(94, null, 98549744u), 
			2947 => new Layout(25, null, 98549456u), 
			2948 => new Layout(17, null, 98548496u), 
			2949 => new Layout(16, 1, 98548704u), 
			2950 => new Layout(12, 1, 98548240u), 
			2951 => new Layout(12, 13, 98548016u), 
			2952 => new Layout(4, 1, 98548368u), 
			_ => throw new ArgumentOutOfRangeException("notification", "Not a Michaela world notification"), 
		};
	}

	public static Snapshot Decode(ushort notification, ReadOnlySpan<byte> body)
	{
		Layout layout = LayoutFor(notification);
		int num = ((!layout.FixedCount.HasValue) ? 4 : 0);
		if (body.Length < num)
		{
			throw Bad("Truncated count");
		}
		int num2 = (body.Length - num) / layout.RecordBytes;
		int? fixedCount = layout.FixedCount;
		int num3;
		if (fixedCount.HasValue)
		{
			int valueOrDefault = fixedCount.GetValueOrDefault();
			num3 = valueOrDefault;
		}
		else
		{
			num3 = (int)BinaryPrimitives.ReadUInt32LittleEndian(body);
		}
		uint num4 = (uint)num3;
		if (num4 > num2)
		{
			throw Bad("Count exceeds captured body");
		}
		int consumedBytes = checked(num + (int)num4 * layout.RecordBytes);
		byte[][] array = new byte[num4][];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = body.Slice(num + i * layout.RecordBytes, layout.RecordBytes).ToArray();
		}
		return new Snapshot(array, consumedBytes);
	}

	public static byte[] Encode(ushort notification, IReadOnlyList<byte[]> records)
	{
		ArgumentNullException.ThrowIfNull(records, "records");
		Layout layout = LayoutFor(notification);
		int? fixedCount = layout.FixedCount;
		if (fixedCount.HasValue)
		{
			int valueOrDefault = fixedCount.GetValueOrDefault();
			if (records.Count != valueOrDefault)
			{
				goto IL_0058;
			}
		}
		if (!records.Any((byte[] r) => r == null || r.Length != layout.RecordBytes))
		{
			int num = ((!layout.FixedCount.HasValue) ? 4 : 0);
			byte[] array = new byte[checked(num + records.Count * layout.RecordBytes)];
			if (num != 0)
			{
				BinaryPrimitives.WriteInt32LittleEndian(array, records.Count);
			}
			for (int num2 = 0; num2 < records.Count; num2++)
			{
				records[num2].CopyTo(array, num + num2 * layout.RecordBytes);
			}
			return array;
		}
		goto IL_0058;
		IL_0058:
		throw Bad("Wrong packed record width/count");
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("CN Michaela world: " + reason);
	}
}
