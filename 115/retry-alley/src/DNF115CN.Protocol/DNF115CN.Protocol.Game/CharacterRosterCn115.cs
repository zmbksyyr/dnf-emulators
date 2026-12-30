using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CharacterRosterCn115
{
	// Shared server/codec safety bound, not a claim about a purchasable limit.
	public const int MaximumEntries = 1024;
	public const int CapacityOffset = 3;
	public const int CountOffset = 7;

	public sealed record Equipment(byte Slot, uint ItemId, byte[] Blob, byte[] UnknownTail);

	public sealed record Entry(ushort Key, byte[] Name, byte[] UnknownPrefix, Equipment[] EquipmentRows, byte[] TailPrefix, byte[][] Extensions, byte[] TailSuffix);

	public sealed record Roster(byte[] Header, Entry[] Entries, byte[] Footer);

	public static Roster Parse(byte[] plain)
	{
		ArgumentNullException.ThrowIfNull(plain, "plain");
		MemoryStream input = new MemoryStream(plain, writable: false);
		BinaryReader reader;
		try
		{
			reader = new BinaryReader(input);
			try
			{
				byte[] array = Take(15);
				if (array[0] != 2)
				{
					throw new InvalidDataException("Expected OP2 mode2");
				}
				int num = Count(BinaryPrimitives.ReadUInt16LittleEndian(array.AsSpan(13)), MaximumEntries);
				Entry[] array2 = new Entry[num];
				for (int i = 0; i < num; i++)
				{
					ushort key = BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
					uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
					if ((num2 < 1 || num2 > 30) ? true : false)
					{
						throw new InvalidDataException("Invalid roster name length");
					}
					byte[] name = Take((int)num2);
					byte[] unknownPrefix = Take(7);
					Equipment[] array3 = new Equipment[Take(1)[0]];
					for (int j = 0; j < array3.Length; j++)
					{
						byte slot = Take(1)[0];
						uint itemId = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
						uint num3 = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
						if (num3 > 65536)
						{
							throw new InvalidDataException("Excessive equipment blob");
						}
						array3[j] = new Equipment(slot, itemId, Take((int)num3), Take(26));
					}
					byte[] tailPrefix = Take(8);
					byte[][] array4 = new byte[Count(Take(1)[0], 1)][];
					for (int k = 0; k < array4.Length; k++)
					{
						array4[k] = Take(6);
					}
					array2[i] = new Entry(key, name, unknownPrefix, array3, tailPrefix, array4, Take(93));
				}
				byte[] footer = Take(10);
				if (input.Position != input.Length)
				{
					throw new InvalidDataException("Unexpected roster trailing data");
				}
				return new Roster(array, array2, footer);
			}
			finally
			{
				if (reader != null)
				{
					((IDisposable)reader).Dispose();
				}
			}
		}
		finally
		{
			if (input != null)
			{
				((IDisposable)input).Dispose();
			}
		}
		static int Count(int value, int limit)
		{
			if (value > limit)
			{
				throw new InvalidDataException("Excessive CN115 roster count");
			}
			return value;
		}
		byte[] Take(int count)
		{
			if (count < 0 || count > input.Length - input.Position)
			{
				throw new InvalidDataException("Truncated CN115 roster");
			}
			return reader.ReadBytes(count);
		}
	}

	public static byte[] Build(Roster roster)
	{
		ArgumentNullException.ThrowIfNull(roster, "roster");
		using MemoryStream memoryStream = new MemoryStream();
		BinaryWriter writer = new BinaryWriter(memoryStream);
		try
		{
			if (roster.Header.Length != 15 || roster.Header[0] != 2 || roster.Entries.Length > MaximumEntries)
			{
				throw new ArgumentException("Invalid roster header or count");
			}
			writer.Write(roster.Header.AsSpan(0, 13));
			writer.Write((ushort)roster.Entries.Length);
			Entry[] entries = roster.Entries;
			foreach (Entry entry in entries)
			{
				int num = entry.Name.Length;
				bool flag = ((num < 1 || num > 30) ? true : false);
				if (flag || entry.EquipmentRows.Length > 255 || entry.Extensions.Length > 1)
				{
					throw new ArgumentException("Invalid roster entry lengths");
				}
				writer.Write(entry.Key);
				writer.Write((uint)entry.Name.Length);
				writer.Write(entry.Name);
				Fixed(entry.UnknownPrefix, 7);
				writer.Write((byte)entry.EquipmentRows.Length);
				Equipment[] equipmentRows = entry.EquipmentRows;
				foreach (Equipment equipment in equipmentRows)
				{
					if (equipment.Blob.Length > 65536)
					{
						throw new ArgumentException("Excessive equipment blob");
					}
					writer.Write(equipment.Slot);
					writer.Write(equipment.ItemId);
					writer.Write((uint)equipment.Blob.Length);
					writer.Write(equipment.Blob);
					Fixed(equipment.UnknownTail, 26);
				}
				Fixed(entry.TailPrefix, 8);
				writer.Write((byte)entry.Extensions.Length);
				byte[][] extensions = entry.Extensions;
				for (num = 0; num < extensions.Length; num++)
				{
					Fixed(extensions[num], 6);
				}
				Fixed(entry.TailSuffix, 93);
			}
			Fixed(roster.Footer, 10);
			return memoryStream.ToArray();
		}
		finally
		{
			if (writer != null)
			{
				((IDisposable)writer).Dispose();
			}
		}
		void Fixed(byte[] bytes, int count)
		{
			if (bytes.Length != count)
			{
				throw new ArgumentException("Invalid fixed field width");
			}
			writer.Write(bytes);
		}
	}
}
