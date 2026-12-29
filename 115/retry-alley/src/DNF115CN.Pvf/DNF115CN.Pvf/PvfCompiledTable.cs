using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DNF115CN.Pvf;

public sealed record PvfCompiledTable(string Path, string Sha256, int Bytes, uint[] Header, PvfCompiledRecord[] Records, PvfCompiledReference[] Columns)
{
	private ref struct Reader(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> pool, int position)
	{
		private readonly ReadOnlySpan<byte> data = bytes;

		private readonly ReadOnlySpan<byte> names = pool;

		public int Position = position;

		private ReadOnlySpan<byte> Take(int n)
		{
			if (n < 0 || n > data.Length - Position)
			{
				throw Bad("Truncated record/cell/reference");
			}
			ReadOnlySpan<byte> result = data.Slice(Position, n);
			Position += n;
			return result;
		}

		public uint U32()
		{
			return BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
		}

		public ulong U64()
		{
			return BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
		}

		public int Count(int minimumBytes)
		{
			ulong num = U64();
			if (num > (ulong)((data.Length - Position) / minimumBytes))
			{
				throw Bad("Impossible record count");
			}
			return checked((int)num);
		}

		public string Name()
		{
			ulong num = U64();
			ulong num2 = U64();
			if (num > num2)
			{
				ulong num3 = num2;
				num2 = num;
				num = num3;
			}
			if (num2 > (ulong)names.Length)
			{
				throw Bad("Name outside string pool");
			}
			try
			{
				return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(names.Slice((int)num, checked((int)(num2 - num))));
			}
			catch (DecoderFallbackException)
			{
				throw Bad("Invalid name encoding");
			}
		}

		public PvfCompiledReference Reference()
		{
			string name = Name();
			int num = Count(8);
			ulong[] array = new ulong[num];
			for (int i = 0; i < num; i++)
			{
				array[i] = U64();
			}
			return new PvfCompiledReference(name, array);
		}

		public PvfCompiledCell Cell()
		{
			uint num = U32();
			switch (num)
			{
			case 1u:
			{
				string text = Name();
				return new PvfCompiledCell(num, null, null, text);
			}
			case 2u:
			{
				uint value = U32();
				string text = Name();
				uint? index = value;
				return new PvfCompiledCell(num, null, null, text, index);
			}
			case 3u:
			{
				byte? b = Take(1)[0];
				return new PvfCompiledCell(num, null, b);
			}
			case 4u:
			case 5u:
			{
				double num2 = BitConverter.Int64BitsToDouble((long)U64());
				if (!double.IsFinite(num2))
				{
					throw Bad("Non-finite numeric cell");
				}
				return new PvfCompiledCell(num, num2);
			}
			case 6u:
			case 7u:
			{
				byte[] opaque = Take(5).ToArray();
				return new PvfCompiledCell(num, null, null, null, null, opaque);
			}
			default:
			{
				byte[] opaque = Array.Empty<byte>();
				return new PvfCompiledCell(num, null, null, null, null, opaque);
			}
			}
		}
	}

	public IEnumerable<PvfCompiledRecord> Named(string name)
	{
		return Records.Where((PvfCompiledRecord r) => r.Name == name);
	}

	public static PvfCompiledTable Decode(string path, ReadOnlySpan<byte> raw)
	{
		if (raw.Length < 36)
		{
			throw Bad("Truncated header");
		}
		uint[] array = new uint[9];
		for (int i = 0; i < 9; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(i * 4));
		}
		long num = (long)array[5] + 4L;
		long num2 = (long)array[7] + 4L;
		if (array[0] != 1 || num < 36 || num > raw.Length || num2 < num || num2 >= raw.Length || array[1] > (num - 36) / 44)
		{
			throw Bad("Invalid compiled-table boundaries/version");
		}
		int j;
		for (j = (int)num2; j < raw.Length && raw[j] == 0; j++)
		{
		}
		if (j == raw.Length || raw[j] != 91)
		{
			throw Bad("Missing declared string pool");
		}
		ReadOnlySpan<byte> pool = raw.Slice(j);
		Reader reader = new Reader(raw.Slice(0, (int)num), pool, 36);
		PvfCompiledRecord[] records = new PvfCompiledRecord[array[1]];
		for (int k = 0; k < records.Length; k++)
		{
			int position = reader.Position;
			string name = reader.Name();
			uint flags = reader.U32();
			long num3 = (long)reader.U64();
			int num4 = reader.Count(4);
			int num5 = reader.Count(24);
			if (num3 < -1 || num3 >= records.Length)
			{
				throw Bad("Invalid record parent");
			}
			PvfCompiledCell[] array2 = new PvfCompiledCell[num4];
			for (int l = 0; l < num4; l++)
			{
				array2[l] = reader.Cell();
			}
			PvfCompiledReference[] array3 = new PvfCompiledReference[num5];
			for (int m = 0; m < num5; m++)
			{
				array3[m] = reader.Reference();
			}
			records[k] = new PvfCompiledRecord(k, position, name, flags, num3, array2, array3);
		}
		if (reader.Position != (int)num)
		{
			throw Bad("Record stream does not end at declared cell boundary");
		}
		reader = new Reader(raw.Slice(0, j), pool, (int)num);
		List<PvfCompiledReference> list = new List<PvfCompiledReference>();
		while (reader.Position < (int)num2)
		{
			int position2 = reader.Position;
			if (raw.Slice(position2, (int)num2 - position2).IndexOfAnyExcept((byte)0) < 0)
			{
				break;
			}
			list.Add(reader.Reference());
			if (reader.Position > (int)num2)
			{
				throw Bad("Column crosses declared trailer boundary");
			}
		}
		foreach (PvfCompiledReference item in records.SelectMany((PvfCompiledRecord r) => r.References).Concat(list))
		{
			if (item.Records.Any((ulong r) => r >= (ulong)records.Length))
			{
				throw Bad("Reference outside record table");
			}
		}
		return new PvfCompiledTable(path, Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant(), raw.Length, array, records, list.ToArray());
	}

	private static PvfFormatException Bad(string reason)
	{
		return new PvfFormatException("CTP: " + reason);
	}
}
