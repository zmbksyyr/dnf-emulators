using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DiregieRaidCn115
{
	public sealed record NativeEvent(int First, int Second, int Third);

	public sealed record NativeMapOrder(int First, int Second, int Third, int Fourth, int Fifth);

	public const byte RaidId = 14;

	public const ushort MapOrder = 1778;

	public const ushort Locations = 2786;

	public const ushort Objects = 2787;

	public const ushort Islands = 2788;

	public const ushort Buffs = 2789;

	public const ushort Event = 2790;

	public static NativeMapOrder ParseMapOrder(ReadOnlySpan<byte> body)
	{
		Extent(body.Length, 25);
		if (body[0] != 14 || BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)) != 1)
		{
			throw new InvalidDataException("Unowned Diregie map event dialect");
		}
		return new NativeMapOrder(BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(13)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(17)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(21)));
	}

	public static byte[] EncodeMapOrder(NativeMapOrder value)
	{
		byte[] array = new byte[25];
		array[0] = 14;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), 1);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(5), value.First);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(9), value.Second);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(13), value.Third);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(17), value.Fourth);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(21), value.Fifth);
		return array;
	}

	public static byte[][] ParseLocations(ReadOnlySpan<byte> body)
	{
		return Rows(body, 14);
	}

	public static byte[][] ParseObjects(ReadOnlySpan<byte> body)
	{
		return Rows(body, 64);
	}

	public static byte[][] ParseIslands(ReadOnlySpan<byte> body)
	{
		return Rows(body, 93);
	}

	public static byte[][] ParseBuffs(ReadOnlySpan<byte> body)
	{
		return Rows(body, 36);
	}

	public static byte[] EncodeLocations(IReadOnlyList<byte[]> rows)
	{
		return EncodeRows(rows, 14);
	}

	public static byte[] EncodeObjects(IReadOnlyList<byte[]> rows)
	{
		return EncodeRows(rows, 64);
	}

	public static byte[] EncodeIslands(IReadOnlyList<byte[]> rows)
	{
		return EncodeRows(rows, 93);
	}

	public static byte[] EncodeBuffs(IReadOnlyList<byte[]> rows)
	{
		return EncodeRows(rows, 36);
	}

	public static NativeEvent ParseEvent(ReadOnlySpan<byte> body)
	{
		Extent(body.Length, 12);
		return new NativeEvent(BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(8)));
	}

	public static byte[] EncodeEvent(NativeEvent value)
	{
		byte[] array = new byte[12];
		BinaryPrimitives.WriteInt32LittleEndian(array, value.First);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), value.Second);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), value.Third);
		return array;
	}

	private static byte[][] Rows(ReadOnlySpan<byte> body, int width)
	{
		if (body.Length < 4)
		{
			throw new InvalidDataException("Truncated Diregie row count");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		if (num > (body.Length - 4) / width)
		{
			throw new InvalidDataException("Truncated Diregie row vector");
		}
		int semantic = checked(4 + (int)num * width);
		Extent(body.Length, semantic);
		byte[][] array = new byte[num][];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = body.Slice(4 + i * width, width).ToArray();
		}
		return array;
	}

	private static byte[] EncodeRows(IReadOnlyList<byte[]> rows, int width)
	{
		if (rows.Any((byte[] row) => row == null || row.Length != width))
		{
			throw new ArgumentException("Invalid Diregie native row width");
		}
		byte[] array = new byte[checked(4 + rows.Count * width)];
		BinaryPrimitives.WriteInt32LittleEndian(array, rows.Count);
		for (int num = 0; num < rows.Count; num++)
		{
			rows[num].CopyTo(array, 4 + num * width);
		}
		return array;
	}

	private static void Extent(int actual, int semantic)
	{
		if (actual != semantic && actual != Align(semantic) && actual != (long)semantic + 5L && actual != Align((long)semantic + 5L))
		{
			throw new InvalidDataException("Invalid Diregie notification extent");
		}
		static long Align(long size)
		{
			return (size + 15) / 16 * 16;
		}
	}
}
