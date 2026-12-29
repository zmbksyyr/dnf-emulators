using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class NpcFavorCn115
{
	public sealed record Color(byte Slot, byte Value);

	public sealed record Request(byte Operation, uint Npc, byte Space, short Slot, Color[] Colors);

	public sealed record Entry(uint Npc, uint Point, byte Opaque, Color[] Colors);

	public const ushort OperationOpCode = 806;

	public const ushort SnapshotOpCode = 733;

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 && body.Length != 16)
		{
			throw new InvalidDataException("Invalid favor request length");
		}
		byte b = body[0];
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
		if ((num > int.MaxValue || num == 0) ? true : false)
		{
			throw new InvalidDataException("Invalid favor NPC");
		}
		if ((b == 0 || b == 2) ? true : false)
		{
			if (body.Length != 8)
			{
				throw new InvalidDataException("Invalid gift request length");
			}
			return new Request(b, num, body[5], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(6)), Array.Empty<Color>());
		}
		bool flag = b != 1;
		if (!flag)
		{
			byte b2 = body[5];
			bool flag2 = ((b2 < 1 || b2 > 4) ? true : false);
			flag = flag2;
		}
		if (flag || 6 + body[5] * 2 > body.Length)
		{
			throw new InvalidDataException("Invalid favor dye request");
		}
		Color[] array = new Color[body[5]];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = new Color(body[6 + i * 2], body[7 + i * 2]);
		}
		if (array.Any((Color c) => c.Slot > 4 || (c.Slot == 4 && c.Value != 0)) || array.Select((Color c) => c.Slot).Distinct().Count() != array.Length)
		{
			throw new InvalidDataException("Invalid or duplicate NPC dye slot");
		}
		return new Request(b, num, 0, 0, array);
	}

	public static byte[] GiftResult(byte operation, uint npc, ushort delta, uint total, byte opaque)
	{
		if ((operation != 0 && operation != 2) || 1 == 0)
		{
			throw new ArgumentOutOfRangeException("operation");
		}
		byte[] array = new byte[16]
		{
			1, operation, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), npc);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), delta);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), total);
		array[12] = opaque;
		return array;
	}

	public static byte[] DyeResult(Request request)
	{
		if (request.Operation != 1)
		{
			throw new ArgumentException("Expected dye operation");
		}
		byte[] array = new byte[16]
		{
			1, 1, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), request.Npc);
		array[6] = checked((byte)request.Colors.Length);
		for (int i = 0; i < request.Colors.Length; i++)
		{
			array[7 + i * 2] = request.Colors[i].Slot;
			array[8 + i * 2] = request.Colors[i].Value;
		}
		return array;
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}

	public static byte[] Snapshot(IReadOnlyList<Entry> entries)
	{
		if (entries.Count > 255 || entries.Select((Entry e) => e.Npc).Distinct().Count() != entries.Count || entries.Any((Entry e) => e.Colors.Length > 4 || e.Colors.Any((Color c) => c.Slot > 3)))
		{
			throw new ArgumentException("Invalid favor snapshot");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)entries.Count);
		foreach (Entry entry in entries)
		{
			binaryWriter.Write(entry.Npc);
			binaryWriter.Write(entry.Point);
			binaryWriter.Write(entry.Opaque);
			binaryWriter.Write((byte)entry.Colors.Length);
			Color[] colors = entry.Colors;
			foreach (Color color in colors)
			{
				binaryWriter.Write(color.Slot);
				binaryWriter.Write(color.Value);
			}
		}
		byte[] array = new byte[(memoryStream.Length + 7) / 8 * 8];
		memoryStream.ToArray().CopyTo(array, 0);
		return array;
	}
}
