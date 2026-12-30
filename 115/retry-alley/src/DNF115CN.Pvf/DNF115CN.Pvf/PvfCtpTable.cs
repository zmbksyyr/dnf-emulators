using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace DNF115CN.Pvf;

public sealed class PvfCtpTable
{
	public sealed record Value(double? Number, string? Text)
	{
		public int Integer
		{
			get
			{
				double? number = Number;
				if (number.HasValue)
				{
					double valueOrDefault = number.GetValueOrDefault();
					if (valueOrDefault == Math.Floor(valueOrDefault) && valueOrDefault >= -2147483648.0 && valueOrDefault <= 2147483647.0)
					{
						return (int)valueOrDefault;
					}
				}
				throw new InvalidDataException($"CTP value {this} is not an integer");
			}
		}
	}

	public sealed record Record(int Index, string Key, uint Flags, long Parent, Value[] Values, IReadOnlyList<(string Key, int[] Records)> Children);

	public IReadOnlyList<Record> Records { get; }

	public IReadOnlyList<(string Key, int[] Records)> Roots { get; }

	public PvfCtpTable(byte[] data)
	{
		if (data.Length < 36 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 1)
		{
			throw Bad("header");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
		long num2;
		long num3;
		checked
		{
			num2 = (long)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(20)) + 4;
			num3 = (long)BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(28)) + 4;
			if (num == 0 || num > 100000 || num2 < 36 || num3 < num2 || num3 >= data.Length)
			{
				throw Bad("bounds");
			}
		}
		int pool;
		for (pool = checked((int)num3); pool < data.Length && data[pool] == 0; pool++)
		{
		}
		if (pool >= data.Length || data[pool] != 91)
		{
			throw Bad("label pool");
		}
		int at = 36;
		List<Record> list = new List<Record>((int)num);
		for (int i = 0; i < num; i++)
		{
			string key = Label(U(), U());
			uint flags = U32();
			long num4 = (long)U();
			ulong num5 = U();
			ulong num6 = U();
			if (num5 > 100000 || num6 > 100000 || num4 < -1 || num4 >= num)
			{
				throw Bad("record " + i);
			}
			Value[] array = new Value[num5];
			for (ulong num7 = 0uL; num7 < num5; num7++)
			{
				uint num8 = U32();
				switch (num8)
				{
				case 1u:
					array[num7] = new Value(null, Label(U(), U()));
					break;
				case 2u:
				{
					uint value = U32();
					array[num7] = new Value(null, $"{value}:{Label(U(), U())}");
					break;
				}
				case 3u:
					array[num7] = new Value((int)data[at], null);
					at++;
					break;
				case 4u:
				case 5u:
					array[num7] = new Value(BinaryPrimitives.ReadDoubleLittleEndian(data.AsSpan(at)), null);
					at += 8;
					break;
				case 6u:
				case 7u:
					array[num7] = new Value(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at)), null);
					at += 5;
					break;
				default:
					throw Bad($"value tag {num8} in record {i}");
				}
			}
			List<(string, int[])> list2 = new List<(string, int[])>();
			for (ulong num9 = 0uL; num9 < num6; num9++)
			{
				string item = Label(U(), U());
				ulong num10 = U();
				if (num10 > num)
				{
					throw Bad("child count");
				}
				int[] array2 = new int[num10];
				for (ulong num11 = 0uL; num11 < num10; num11++)
				{
					nint num12 = checked((nint)num11);
					ulong num13 = U();
					if (num13 >= num)
					{
						throw Bad("child index");
					}
					array2[num12] = (int)num13;
				}
				list2.Add((item, array2));
			}
			list.Add(new Record(i, key, flags, num4, array, list2));
		}
		if (at != num2)
		{
			throw Bad("record area end");
		}
		List<(string, int[])> list3 = new List<(string, int[])>();
		while (at + 24 <= num3)
		{
			string item2 = Label(U(), U());
			ulong num14 = U();
			if (num14 == 0L || num14 > num)
			{
				throw Bad("trailer");
			}
			int[] array3 = new int[num14];
			for (ulong num15 = 0uL; num15 < num14; num15++)
			{
				nint num16 = checked((nint)num15);
				ulong num17 = U();
				if (num17 >= num)
				{
					throw Bad("trailer index");
				}
				array3[num16] = (int)num17;
			}
			list3.Add((item2, array3));
		}
		if (at != num3)
		{
			throw Bad("trailer end");
		}
		Records = list;
		Roots = list3;
		string Label(ulong lo, ulong hi)
		{
			if (hi < lo || (long)hi > (long)(data.Length - pool))
			{
				throw Bad("label range");
			}
			return Encoding.ASCII.GetString(data, pool + (int)lo, (int)(hi - lo));
		}
		ulong U()
		{
			ulong result = BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(at));
			at += 8;
			return result;
		}
		uint U32()
		{
			uint result = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
			at += 4;
			return result;
		}
	}

	public IReadOnlyList<Record> Root(string key)
	{
		return (from i in Roots.Where<(string, int[])>(((string Key, int[] Records) r) => r.Key == key).SelectMany<(string, int[]), int>(((string Key, int[] Records) r) => r.Records)
			select Records[i]).ToArray();
	}

	public IReadOnlyList<Record> Children(Record parent, string key)
	{
		return (from i in parent.Children.Where<(string, int[])>(((string Key, int[] Records) c) => c.Key == key).SelectMany<(string, int[]), int>(((string Key, int[] Records) c) => c.Records)
			select Records[i]).ToArray();
	}

	public Record Single(string key)
	{
		IReadOnlyList<Record> readOnlyList = Root(key);
		if (readOnlyList != null && readOnlyList.Count == 1)
		{
			return readOnlyList[0];
		}
		throw Bad("single " + key);
	}

	public Record Child(Record parent, string key)
	{
		IReadOnlyList<Record> readOnlyList = Children(parent, key);
		if (readOnlyList != null && readOnlyList.Count == 1)
		{
			return readOnlyList[0];
		}
		throw Bad("single " + key + " under " + parent.Key);
	}

	public Record? OptionalChild(Record parent, string key)
	{
		IReadOnlyList<Record> readOnlyList = Children(parent, key);
		if (readOnlyList != null)
		{
			switch (readOnlyList.Count)
			{
			case 1:
				return readOnlyList[0];
			case 0:
				return null;
			}
		}
		throw Bad("repeated " + key + " under " + parent.Key);
	}

	private static InvalidDataException Bad(string what)
	{
		return new InvalidDataException("Invalid CTP " + what);
	}
}
