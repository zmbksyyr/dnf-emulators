using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class WishItemsCn115
{
	public sealed record Request(byte Kind, uint[] Items);

	public const ushort Command = 1346;

	public const ushort Notification = 1280;

	public const int Slots = 5;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 2 || body[0] > 1 || body[1] > 5 || body.Length < 2 + body[1] * 4)
		{
			throw new InvalidDataException("Invalid CN wish list");
		}
		uint[] array = new uint[body[1]];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2 + i * 4));
		}
		if (array.Where((uint num) => num != 0).Distinct().Count() != array.Count((uint num) => num != 0))
		{
			throw new InvalidDataException("Repeated nonempty wish slot");
		}
		return new Request(body[0], array);
	}

	public static byte[] Snapshot(IReadOnlyList<uint> first, IReadOnlyList<uint> second)
	{
		if (first.Count > 5 || second.Count > 5)
		{
			throw new ArgumentOutOfRangeException("first");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)2);
		byte b = 0;
		IReadOnlyList<uint>[] array = new IReadOnlyList<uint>[2] { first, second };
		foreach (IReadOnlyList<uint> readOnlyList in array)
		{
			binaryWriter.Write(b++);
			binaryWriter.Write((byte)readOnlyList.Count);
			foreach (uint item in readOnlyList)
			{
				binaryWriter.Write(item);
			}
		}
		return memoryStream.ToArray();
	}

	public static byte[] Saved(bool success)
	{
		if (success)
		{
			return new byte[1] { 1 };
		}
		return new byte[3] { 0, 1, 0 };
	}
}
