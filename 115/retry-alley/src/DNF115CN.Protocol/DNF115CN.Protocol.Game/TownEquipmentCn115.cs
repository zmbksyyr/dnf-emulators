using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class TownEquipmentCn115
{
	public enum Shape
	{
		Ordinary,
		Avatar,
		Creature
	}

	public sealed record Item(byte[] Prefix, byte[]? Sockets, byte[]? Auxiliary, byte[]? Creature, byte[][] Chronicles, byte[] Extra, byte[][] Seals, byte[] State, MagicSealCn115.Option[]? RandomOptions = null, byte[]? RandomTail = null)
	{
		public byte Slot => Prefix[0];

		public uint Id => BinaryPrimitives.ReadUInt32LittleEndian(Prefix.AsSpan(1));
	}

	public sealed record Collection(Item[] Items, int Consumed);

	public static Collection Parse(byte[] bytes, int count, Func<uint, Shape> classify)
	{
		if ((count < 0 || count > 255) ? true : false)
		{
			throw new ArgumentOutOfRangeException("count");
		}
		int cursor = 0;
		Item[] array = new Item[count];
		HashSet<byte> hashSet = new HashSet<byte>();
		for (int i = 0; i < count; i++)
		{
			byte[] array2 = Take(40);
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(array2.AsSpan(1));
			bool flag = !hashSet.Add(array2[0]);
			if (!flag)
			{
				bool flag2 = ((num == 0 || num == uint.MaxValue) ? true : false);
				flag = flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Invalid mode1 equipment identity");
			}
			Shape shape = classify(num);
			byte[] array3 = null;
			byte[] array4 = null;
			byte[] array5 = null;
			switch (shape)
			{
			case Shape.Avatar:
				array3 = Blob();
				array4 = Blob();
				break;
			case Shape.Creature:
				array5 = Take(5);
				break;
			default:
				throw new InvalidDataException("Unknown equipment shape");
			case Shape.Ordinary:
				break;
			}
			byte[][] chronicles = Rows(8);
			byte[] extra = Take(4);
			byte[][] seals = Rows(4);
			byte[] array6 = Take(3);
			MagicSealCn115.Option[] array7 = new MagicSealCn115.Option[array6[2]];
			if (array7.Length > 3)
			{
				throw new InvalidDataException("Excessive worn magic options");
			}
			for (int j = 0; j < array7.Length; j++)
			{
				byte[] array8 = Take(3);
				array7[j] = new MagicSealCn115.Option(array8[0], array8[1], array8[2]);
			}
			byte[] array9 = ((array7.Length != 0) ? Take(2) : null);
			byte[] array12;
			byte[] array11;
			byte[] array10;
			ReadOnlySpan<byte> readOnlySpan2;
			ReadOnlySpan<byte> readOnlySpan;
			int num2;
			if (array9 != null && array9[1] != byte.MaxValue)
			{
				array10 = array9;
				array11 = Take(4);
				num2 = 0;
				array12 = new byte[array10.Length + array11.Length];
				readOnlySpan = new ReadOnlySpan<byte>(array10);
				readOnlySpan.CopyTo(new Span<byte>(array12).Slice(num2, readOnlySpan.Length));
				num2 += readOnlySpan.Length;
				readOnlySpan2 = new ReadOnlySpan<byte>(array11);
				readOnlySpan2.CopyTo(new Span<byte>(array12).Slice(num2, readOnlySpan2.Length));
				num2 += readOnlySpan2.Length;
				array9 = array12;
			}
			MagicSealCn115.Validate(array7);
			array6[2] = 0;
			int num3 = i;
			byte[] sockets = array3;
			byte[] auxiliary = array4;
			byte[] creature = array5;
			array12 = array6;
			array11 = Take(148);
			num2 = 0;
			array10 = new byte[array12.Length + array11.Length];
			readOnlySpan2 = new ReadOnlySpan<byte>(array12);
			readOnlySpan2.CopyTo(new Span<byte>(array10).Slice(num2, readOnlySpan2.Length));
			num2 += readOnlySpan2.Length;
			readOnlySpan = new ReadOnlySpan<byte>(array11);
			readOnlySpan.CopyTo(new Span<byte>(array10).Slice(num2, readOnlySpan.Length));
			num2 += readOnlySpan.Length;
			array[num3] = new Item(array2, sockets, auxiliary, creature, chronicles, extra, seals, array10, array7, array9);
		}
		return new Collection(array, cursor);
		byte[] Blob()
		{
			uint num4 = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
			if (num4 > 65536)
			{
				throw new InvalidDataException("Excessive mode1 equipment blob");
			}
			return Take((int)num4);
		}
		byte[][] Rows(int width)
		{
			byte b = Take(1)[0];
			byte[][] array13 = new byte[b][];
			for (int k = 0; k < b; k++)
			{
				array13[k] = Take(width);
			}
			return array13;
		}
		byte[] Take(int length)
		{
			if (length < 0 || length > bytes.Length - cursor)
			{
				throw new InvalidDataException("Truncated mode1 equipment");
			}
			byte[] result = bytes.AsSpan(cursor, length).ToArray();
			cursor += length;
			return result;
		}
	}

	public static byte[] Build(Item[] items)
	{
		if (items.Length > 255 || items.Any((Item i) => i.Prefix.Length != 40) || items.Select((Item i) => i.Slot).Distinct().Count() != items.Length || items.Any(delegate(Item i)
		{
			uint id = i.Id;
			return (id == 0 || id == uint.MaxValue) ? true : false;
		}))
		{
			throw new ArgumentException("Invalid equipment collection");
		}
		using MemoryStream memoryStream = new MemoryStream();
		BinaryWriter writer = new BinaryWriter(memoryStream);
		try
		{
			foreach (Item item in items)
			{
				if (item.Prefix.Length != 40 || item.Extra.Length != 4 || item.State.Length != 151 || item.Sockets == null != (item.Auxiliary == null) || (item.Creature != null && (item.Creature.Length != 5 || item.Sockets != null)))
				{
					throw new ArgumentException("Invalid mode1 equipment fields");
				}
				writer.Write(item.Prefix);
				if (item.Sockets != null)
				{
					Blob(item.Sockets);
					Blob(item.Auxiliary);
				}
				if (item.Creature != null)
				{
					writer.Write(item.Creature);
				}
				Rows(item.Chronicles, 8);
				writer.Write(item.Extra);
				Rows(item.Seals, 4);
				MagicSealCn115.Option[] array = item.RandomOptions ?? Array.Empty<MagicSealCn115.Option>();
				MagicSealCn115.Validate(array);
				if (item.State[2] != 0)
				{
					throw new ArgumentException("Use explicit worn random options");
				}
				writer.Write(item.State.AsSpan(0, 2));
				writer.Write((byte)array.Length);
				MagicSealCn115.Option[] array2 = array;
				foreach (MagicSealCn115.Option option in array2)
				{
					writer.Write(option.Type);
					writer.Write(option.Value1);
					writer.Write(option.Value2);
				}
				byte[] randomTail = item.RandomTail;
				if (randomTail != null && (array.Length == 0 || randomTail.Length < 2 || randomTail.Length != ((randomTail[1] == byte.MaxValue) ? 2 : 6)))
				{
					throw new ArgumentException("Invalid random option tail");
				}
				if (array.Length != 0)
				{
					writer.Write(item.RandomTail ?? new byte[2] { 0, 255 });
				}
				writer.Write(item.State.AsSpan(3));
			}
			return memoryStream.ToArray();
		}
		finally
		{
			if (writer != null)
			{
				((IDisposable)writer).Dispose();
			}
		}
		void Blob(byte[] value)
		{
			if (value.Length > 65536)
			{
				throw new ArgumentException("Excessive equipment blob");
			}
			writer.Write((uint)value.Length);
			writer.Write(value);
		}
		void Rows(byte[][] rows, int width)
		{
			if (rows.Length > 255 || rows.Any((byte[] r) => r.Length != width))
			{
				throw new ArgumentException("Invalid equipment rows");
			}
			writer.Write((byte)rows.Length);
			foreach (byte[] buffer in rows)
			{
				writer.Write(buffer);
			}
		}
	}
}
