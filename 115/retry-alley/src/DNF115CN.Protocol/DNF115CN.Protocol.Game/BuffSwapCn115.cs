using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class BuffSwapCn115
{
	public sealed record Request(ushort Skill, byte Target, byte Space, ushort Slot)
	{
		public bool Empty
		{
			get
			{
				if (Space == 50)
				{
					return Slot == ushort.MaxValue;
				}
				return false;
			}
		}
	}

	public sealed record Entry(byte Target, byte Space, ushort Slot);

	public const ushort EditOpCode = 1421;

	public const ushort SnapshotOpCode = 1361;

	public const byte SkillTarget = 50;

	public const byte EmptySpace = 50;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 6 && length != 8) || 1 == 0)
		{
			throw new InvalidDataException("Invalid CN buff registration length");
		}
		return new Request(BinaryPrimitives.ReadUInt16LittleEndian(body), body[2], body[3], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4)));
	}

	public static byte[] Result(bool success, ushort error = 19)
	{
		byte[] array = new byte[8]
		{
			success ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0,
			0,
			0
		};
		if (!success)
		{
			if (error == 256)
			{
				throw new ArgumentException("Buff error requires a structured detail");
			}
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		}
		return array;
	}

	public static byte[] Snapshot(ushort skill, IReadOnlyList<Entry> entries)
	{
		if (entries.Count > 50 || entries.Any((Entry e) => e.Target >= 50 || e.Space == 50 || e.Slot == ushort.MaxValue) || entries.Select((Entry e) => e.Target).Distinct().Count() != entries.Count)
		{
			throw new ArgumentException("Invalid CN buff snapshot");
		}
		byte[] array = new byte[(3 + 5 * entries.Count + 15) / 16 * 16];
		BinaryPrimitives.WriteUInt16LittleEndian(array, skill);
		array[2] = checked((byte)entries.Count);
		for (int num = 0; num < entries.Count; num++)
		{
			Entry entry = entries[num];
			int num2 = 3 + num * 5;
			array[num2] = 1;
			array[num2 + 1] = entry.Target;
			array[num2 + 2] = entry.Space;
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num2 + 3), entry.Slot);
		}
		return array;
	}
}
