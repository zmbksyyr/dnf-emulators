using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class NabelCn115
{
	public sealed record ObjectEvent(int Type, int Object, ushort Location)
	{
		public byte NativeFlag { get; init; }

		public int NativeA { get; init; }

		public int NativeB { get; init; }

		public int NativeC { get; init; }

		public int NativeD { get; init; }

		public ushort Target { get; init; }

		public int NativeE { get; init; }

		public long NativeTail { get; init; } = -1L;
	}

	public sealed record Location(ushort Index, bool Locked)
	{
		public byte NativeFlag { get; init; }

		public int NativeA { get; init; }

		public int NativeB { get; init; }

		public int NativeC { get; init; }

		public int Area { get; init; } = 7;
	}

	public sealed record ObjectState(int Type, long[] Hp, sbyte HpLock, ushort Location, bool Battle, int Level)
	{
		public int NativeA { get; init; }

		public int NativeB { get; init; }
	}

	public sealed record Party(int Index, int CoinsUsed, long[] Effects);

	public const ushort Event = 2684;

	public const ushort Locations = 2685;

	public const ushort Objects = 2686;

	public const ushort Buffs = 2687;

	public const ushort Parties = 2688;

	public const ushort UseBuff = 2309;

	public const ushort ObjectDamage = 2305;

	public const ushort PartyCommand = 2304;

	public const ushort MapMove = 2070;

	public const int NoBuff = 6;

	public const int NoArea = 7;

	public const int BuffKinds = 6;

	public static byte[] EncodeEvent(ObjectEvent row)
	{
		if (row.Object <= 0)
		{
			throw new ArgumentException("Invalid Nabel event object");
		}
		byte[] array = new byte[41];
		BinaryPrimitives.WriteInt32LittleEndian(array, row.Type);
		array[4] = row.NativeFlag;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), row.NativeA);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9), row.NativeB);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(13), row.Object);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(17), row.Location);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(19), row.NativeC);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(23), row.NativeD);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(27), row.Target);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(29), row.NativeE);
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(33), row.NativeTail);
		return array;
	}

	public static byte[] EncodeLocations(IReadOnlyList<Location> rows)
	{
		if (rows.Select((Location r) => r.Index).Distinct().Count() != rows.Count || rows.Any(delegate(Location r)
		{
			int area = r.Area;
			return (area < 0 || area > 7) ? true : false;
		}))
		{
			throw new ArgumentException("Invalid Nabel board locations");
		}
		byte[] array;
		checked
		{
			array = new byte[4 + rows.Count * 20];
			BinaryPrimitives.WriteUInt32LittleEndian(array, (uint)rows.Count);
		}
		for (int num = 0; num < rows.Count; num++)
		{
			Location location = rows[num];
			Span<byte> destination = array.AsSpan(4 + num * 20, 20);
			BinaryPrimitives.WriteUInt16LittleEndian(destination, location.Index);
			destination[2] = (location.Locked ? ((byte)1) : ((byte)0));
			destination[3] = location.NativeFlag;
			BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(4), location.NativeA);
			BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(8), location.NativeB);
			BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(12), location.NativeC);
			BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(16), location.Area);
		}
		return array;
	}

	public static byte[] EncodeObjects(IReadOnlyList<ObjectState> rows)
	{
		if (rows.Any((ObjectState r) => r.Type <= 0 || r.Hp.Length != 10 || r.Level < 0) || rows.Select((ObjectState r) => r.Type).Distinct().Count() != rows.Count)
		{
			throw new ArgumentException("Invalid Nabel board objects");
		}
		byte[] array;
		checked
		{
			array = new byte[4 + rows.Count * 100];
			BinaryPrimitives.WriteUInt32LittleEndian(array, (uint)rows.Count);
		}
		for (int num = 0; num < rows.Count; num++)
		{
			ObjectState objectState = rows[num];
			Span<byte> destination = array.AsSpan(4 + num * 100, 100);
			BinaryPrimitives.WriteInt32LittleEndian(destination, objectState.Type);
			for (int num2 = 0; num2 < 10; num2++)
			{
				BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(4 + num2 * 8), objectState.Hp[num2]);
			}
			destination[84] = (byte)objectState.HpLock;
			BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(85), objectState.NativeA);
			BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(89), objectState.NativeB);
			BinaryPrimitives.WriteUInt16LittleEndian(destination.Slice(93), objectState.Location);
			destination[95] = (objectState.Battle ? ((byte)1) : ((byte)0));
			BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(96), objectState.Level);
		}
		return array;
	}

	public static byte[] EncodeBuffs(IReadOnlyList<byte> stock, int used = 6, int party = 0)
	{
		bool flag = stock.Count != 6;
		if (!flag)
		{
			bool flag2 = ((used < 0 || used > 6) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			bool flag2 = ((party < 0 || party > 3) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			throw new ArgumentException("Invalid Nabel raid skill stock");
		}
		byte[] array = new byte[14];
		for (int i = 0; i < 6; i++)
		{
			array[i] = stock[i];
		}
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(6), used);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(10), party);
		return array;
	}

	public static byte[] EncodeParties(IReadOnlyList<Party> rows)
	{
		if (rows.Count > 3 || rows.Select((Party r) => r.Index).Distinct().Count() != rows.Count || rows.Any(delegate(Party r)
		{
			int index = r.Index;
			bool flag = ((index < 1 || index > 3) ? true : false);
			return flag || r.CoinsUsed < 0 || r.Effects.Length != 6;
		}))
		{
			throw new ArgumentException("Invalid Nabel party rows");
		}
		byte[] array = new byte[1 + rows.Count * 56];
		array[0] = checked((byte)rows.Count);
		for (int num = 0; num < rows.Count; num++)
		{
			Party party = rows[num];
			Span<byte> destination = array.AsSpan(1 + num * 56, 56);
			BinaryPrimitives.WriteInt32LittleEndian(destination, party.Index);
			BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(4), party.CoinsUsed);
			for (int num2 = 0; num2 < 6; num2++)
			{
				BinaryPrimitives.WriteInt64LittleEndian(destination.Slice(8 + num2 * 8), party.Effects[num2]);
			}
		}
		return array;
	}

	public static int ParseUseBuff(ReadOnlySpan<byte> body)
	{
		if (body.Length < 5)
		{
			throw new InvalidDataException("Truncated Nabel raid skill request");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
		if ((num < 0 || num >= 6) ? true : false)
		{
			throw new InvalidDataException("Unknown Nabel raid skill");
		}
		return num;
	}

	public static byte[] UseBuffResult(bool success, ushort error = 0)
	{
		return new byte[3]
		{
			success ? ((byte)1) : ((byte)0),
			(byte)error,
			(byte)(error >> 8)
		};
	}
}
