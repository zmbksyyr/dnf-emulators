using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class OzmaRaidCn115
{
	public sealed record SanityRow(int Character, int Current, int Maximum, bool Exhausted);

	public sealed record Movement(ushort Character, byte X, byte Y, byte Slot, int SpawnX, int SpawnY);

	public const ushort SpendSanity = 1899;

	public const ushort InnerMove = 1901;

	public const ushort Sanity = 2058;

	public static byte DungeonState(string state)
	{
		return state switch
		{
			"open" => (byte)0, 
			"close" => (byte)1, 
			"hide" => (byte)2, 
			"clear" => (byte)3, 
			_ => throw new InvalidDataException("Unknown Ozma dungeon state"), 
		};
	}

	public static byte[] RosterSanityTail(ReadOnlySpan<byte> tail, int current, int maximum, bool exhausted)
	{
		bool flag = tail.Length != 45 || current < 0 || current > maximum;
		if (!flag)
		{
			bool flag2 = ((maximum <= 0 || maximum > 255) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Invalid Ozma roster sanity");
		}
		byte[] array = tail.ToArray();
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(17), current);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(21), maximum);
		array[25] = (exhausted ? ((byte)1) : ((byte)0));
		return array;
	}

	public static byte[] WithChaosDifficulty(ReadOnlySpan<byte> info, byte chaos)
	{
		if (info.Length < 5 || chaos > 3)
		{
			throw new InvalidDataException("Invalid Ozma dungeon info difficulty");
		}
		byte[] array = info.ToArray();
		array[4] = chaos;
		return array;
	}

	public static byte ParseSpend(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid CN Ozma sanity extent");
		}
		return body[0];
	}

	public static Movement ParseMovement(ReadOnlySpan<byte> body)
	{
		bool flag = body.Length != 16;
		if (!flag)
		{
			ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body);
			bool flag2 = ((num == 0 || num == ushort.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag || body[4] > 3)
		{
			throw new InvalidDataException("Invalid CN Ozma personal move");
		}
		return new Movement(BinaryPrimitives.ReadUInt16LittleEndian(body), body[2], body[3], body[4], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)));
	}

	public static byte[] EncodeSanity(IReadOnlyList<SanityRow> rows)
	{
		if (rows.Count > 12 || rows.Select((SanityRow r) => r.Character).Distinct().Count() != rows.Count || rows.Any((SanityRow r) =>
		{
			int character = r.Character;
			bool flag = ((character <= 0 || character >= 65535) ? true : false);
			bool flag2 = flag || r.Current < 0 || r.Current > r.Maximum;
			if (!flag2)
			{
				int maximum = r.Maximum;
				bool flag3 = ((maximum <= 0 || maximum > 255) ? true : false);
				flag2 = flag3;
			}
			return flag2;
		}))
		{
			throw new InvalidDataException("Invalid owned Ozma sanity rows");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(rows.Count);
		foreach (SanityRow row in rows)
		{
			binaryWriter.Write(row.Character);
			binaryWriter.Write(row.Current);
			binaryWriter.Write(row.Maximum);
			binaryWriter.Write(row.Exhausted);
		}
		return memoryStream.ToArray();
	}
}
