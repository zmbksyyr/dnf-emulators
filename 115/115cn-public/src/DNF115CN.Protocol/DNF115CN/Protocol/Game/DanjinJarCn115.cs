using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DanjinJarCn115
{
	public sealed record Request(byte Mode, ushort Slot, uint Item)
	{
		public uint Count
		{
			get
			{
				if (Mode != 1)
				{
					return 1u;
				}
				return 10u;
			}
		}
	}

	public sealed record Outcome(byte Grade, uint ItemA, uint ItemB, uint QuantityA, uint QuantityB);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 || body[1] > 1)
		{
			throw new InvalidDataException("Invalid danjin jar request");
		}
		return new Request(body[1], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)));
	}

	public static byte[] Success(byte mode, IReadOnlyList<Outcome> rewards, uint tail)
	{
		if (mode > 1 || rewards.Count != ((mode != 1) ? 1 : 10) || rewards.Any((Outcome r) => r.ItemA == 0 || r.ItemB == 0 || r.QuantityA == 0 || r.QuantityB == 0))
		{
			throw new ArgumentException("Invalid danjin jar results");
		}
		byte[] array = new byte[180];
		array[0] = 1;
		array[1] = mode;
		for (int num = 0; num < rewards.Count; num++)
		{
			Span<byte> span = array.AsSpan(6 + num * 17, 17);
			Outcome outcome = rewards[num];
			span[0] = outcome.Grade;
			BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(1), outcome.ItemA);
			BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(5), outcome.ItemB);
			BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(9), outcome.QuantityA);
			BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(13), outcome.QuantityB);
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(176), tail);
		return array;
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[4];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
