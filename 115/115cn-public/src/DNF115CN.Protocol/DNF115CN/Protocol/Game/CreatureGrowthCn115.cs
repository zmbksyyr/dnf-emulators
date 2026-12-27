using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class CreatureGrowthCn115
{
	public sealed record Entry(uint Key, byte Satiety, uint Experience, byte Level, byte[] Name, byte OpaqueTail);

	public const ushort ListNotification = 105;

	public const ushort GrowthNotification = 102;

	private static void Validate(Entry e)
	{
		if (e.Key == 0 || e.Satiety > 100 || e.Level == 0 || e.Name.Length >= 30 || ((ReadOnlySpan<byte>)e.Name).Contains((byte)0))
		{
			throw new ArgumentException("Invalid ordinary creature growth entry");
		}
	}

	public static byte[] List(IReadOnlyList<Entry> rows)
	{
		if (rows.Count > 255 || rows.Select((Entry e) => e.Key).Distinct().Count() != rows.Count)
		{
			throw new ArgumentException("Invalid creature list");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)rows.Count);
		foreach (Entry row in rows)
		{
			Validate(row);
			binaryWriter.Write(row.Key);
			binaryWriter.Write(row.Satiety);
			binaryWriter.Write((byte)0);
			binaryWriter.Write(row.Experience);
			binaryWriter.Write(row.Level);
			binaryWriter.Write((uint)row.Name.Length);
			binaryWriter.Write(row.Name);
			binaryWriter.Write(row.OpaqueTail);
		}
		byte[] array = new byte[(memoryStream.Length + 7) / 8 * 8];
		memoryStream.ToArray().CopyTo(array, 0);
		return array;
	}

	public static byte[] Growth(Entry e)
	{
		Validate(e);
		byte[] array = new byte[16]
		{
			e.Level, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), e.Experience);
		return array;
	}

	public static byte[] ProjectCore(byte[] stored, uint key)
	{
		if (stored.Length != 212 || key == 0)
		{
			throw new ArgumentException("Invalid creature instance");
		}
		byte[] array = stored.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), key);
		return array;
	}
}
