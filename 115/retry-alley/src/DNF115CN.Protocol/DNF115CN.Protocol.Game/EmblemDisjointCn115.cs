using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class EmblemDisjointCn115
{
	public sealed record Source(uint Slot, uint Item, uint Count);

	public const ushort OpCode = 2408;

	public static Source[] Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 16 || body.Length % 8 != 0)
		{
			throw new InvalidDataException("Invalid emblem disjoint size");
		}
		int num = body[0];
		int num2 = 1 + num * 12;
		bool flag = ((num > 56 || num == 0) ? true : false);
		if (flag || body.Length != (num2 + 7) / 8 * 8 || body.Slice(num2).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid emblem disjoint count or padding");
		}
		Source[] array = new Source[num];
		for (int i = 0; i < num; i++)
		{
			ReadOnlySpan<byte> source = body.Slice(1 + i * 12);
			array[i] = new Source(BinaryPrimitives.ReadUInt32LittleEndian(source), BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(4)), BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(8)));
		}
		if (array.Any(delegate(Source r)
		{
			bool flag2 = (long)r.Slot > 32767L;
			if (!flag2)
			{
				uint item = r.Item;
				bool flag3 = ((item > int.MaxValue || item == 0) ? true : false);
				flag2 = flag3;
			}
			return flag2 || r.Count == 0;
		}) || array.Select((Source r) => r.Slot).Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Invalid emblem disjoint source");
		}
		return array;
	}

	public static byte[] Success(IReadOnlyList<(uint Item, uint Count)> rewards)
	{
		int count = rewards.Count;
		bool flag = ((count > 2 || count == 0) ? true : false);
		if (flag || rewards.Any(((uint Item, uint Count) r) => r.Item == 0 || r.Count == 0) || rewards.Select(((uint Item, uint Count) r) => r.Item).Distinct().Count() != rewards.Count)
		{
			throw new ArgumentException("Invalid emblem disjoint rewards");
		}
		byte[] array = new byte[(5 + rewards.Count * 8 + 7) / 8 * 8];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), (uint)rewards.Count);
		for (int num = 0; num < rewards.Count; num++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5 + num * 8), rewards[num].Item);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9 + num * 8), rewards[num].Count);
		}
		return array;
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
