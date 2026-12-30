using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class StorageListCn115
{
	public static byte[] Build(byte space, ushort capacity, uint gold, IReadOnlyList<byte[]> rows)
	{
		bool flag = ((space == 2 || space == 12 || space == 49) ? true : false);
		if (!flag || rows.Count > capacity || (space != 12 && (gold != 0 || capacity < 8 || capacity > 264 || (capacity - 8) % 16 != 0)) || (space == 12 && capacity == 0 && (gold != 0 || rows.Count != 0)))
		{
			throw new InvalidDataException("Invalid storage header");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(space);
		binaryWriter.Write(capacity);
		if (space == 12)
		{
			binaryWriter.Write(gold);
		}
		binaryWriter.Write(checked((ushort)rows.Count));
		HashSet<short> hashSet = new HashSet<short>();
		foreach (byte[] row in rows)
		{
			if (row.Length != 212)
			{
				throw new InvalidDataException("Storage requires complete CN212 instances");
			}
			short num = BinaryPrimitives.ReadInt16LittleEndian(row);
			if (num < 0 || num >= capacity || !hashSet.Add(num))
			{
				throw new InvalidDataException("Invalid storage slot");
			}
			binaryWriter.Write(row);
		}
		if (space == 2)
		{
			binaryWriter.Write((byte)0);
		}
		return memoryStream.ToArray();
	}
}
