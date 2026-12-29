using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class PrimerTransformCn115
{
	public sealed record Entry(byte Space, short Slot, uint Item, uint Extra, int RowIndex)
	{
		public bool Empty
		{
			get
			{
				uint item = Item;
				if (item == 0 || item == uint.MaxValue)
				{
					return true;
				}
				return false;
			}
		}
	}

	public sealed record Request(byte Opaque, int MaterialGroup, Entry Oath, uint SelectionValue, Entry[] Crystals, byte SingleWindow, byte Caller);

	public const ushort OpCode = 2381;

	public const int SemanticSize = 191;

	public const int WireSize = 192;

	public const short OathSlot = 49;

	public const short CrystalFirstSlot = 38;

	public const int CrystalCount = 11;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((uint)(length - 191) > 1u)
		{
			throw new InvalidDataException("Invalid CN primer transform length");
		}
		Entry[] array = new Entry[11];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = Read(body.Slice(24 + 15 * i, 15));
		}
		return new Request(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), Read(body.Slice(5, 15)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(20)), array, body[189], body[190]);
	}

	public static short CrystalSlot(int index)
	{
		if (index < 0 || index >= 11)
		{
			throw new ArgumentOutOfRangeException("index");
		}
		return checked((short)(38 + index));
	}

	private static Entry Read(ReadOnlySpan<byte> row)
	{
		return new Entry(row[0], BinaryPrimitives.ReadInt16LittleEndian(row.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(3)), BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(7)), BinaryPrimitives.ReadInt32LittleEndian(row.Slice(11)));
	}

	public static byte[] Result(bool success, ushort error, Request? request, uint opaque = 0u)
	{
		byte[] array = new byte[success ? 8 : 16];
		array[0] = (success ? ((byte)1) : ((byte)0));
		int num = (success ? 1 : 3);
		if (!success)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), opaque);
		array[num + 4] = request?.SingleWindow ?? 0;
		array[num + 5] = request?.Caller ?? 0;
		return array;
	}
}
