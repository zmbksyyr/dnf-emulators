using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class EquipmentArmoryCn115
{
	public sealed record Entry(uint Item, uint Quantity);

	public sealed record Snapshot(Entry[] Items, byte[] Extension);

	public const ushort OpCode = 2610;

	public const int Capacity = 2048;

	public const int ExtensionSize = 84;

	public const int BodySize = 16468;

	public static byte[] Build(IEnumerable<Entry> entries, ReadOnlySpan<byte> extension)
	{
		Entry[] array = entries.OrderBy((Entry e) => e.Item).ToArray();
		if (array.Length > 2048 || extension.Length != 84 || array.Any(delegate(Entry e)
		{
			uint item = e.Item;
			return ((item > int.MaxValue || item == 0) ? true : false) || e.Quantity > int.MaxValue;
		}) || array.Select((Entry e) => e.Item).Distinct().Count() != array.Length)
		{
			throw new ArgumentException("Invalid equipment armory snapshot");
		}
		byte[] array2 = new byte[16468];
		for (int num = 0; num < array.Length; num++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num * 8), array[num].Item);
			BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num * 8 + 4), array[num].Quantity);
		}
		extension.CopyTo(array2.AsSpan(16384));
		return array2;
	}

	public static Snapshot Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16468)
		{
			throw new InvalidDataException("Invalid armory snapshot size");
		}
		List<Entry> list = new List<Entry>();
		HashSet<uint> hashSet = new HashSet<uint>();
		for (int i = 0; i < 2048; i++)
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(i * 8));
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(i * 8 + 4));
			if (num != 0 || num2 != 0)
			{
				bool flag = ((num > int.MaxValue || num == 0) ? true : false);
				if (flag || num2 > int.MaxValue || !hashSet.Add(num))
				{
					throw new InvalidDataException("Invalid armory entry");
				}
				list.Add(new Entry(num, num2));
			}
		}
		return new Snapshot(list.ToArray(), body.Slice(16384).ToArray());
	}
}
