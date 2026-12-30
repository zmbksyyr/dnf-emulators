using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class ItemUseCn115
{
	public sealed record Entry(ushort Id, uint First, uint Second);

	public static byte[] BuildSuccess(IReadOnlyList<ushort> affected, byte flag, ushort value, IReadOnlyList<Entry> entries, ReadOnlySpan<byte> trailer)
	{
		if (affected.Count > 255 || entries.Count > 255 || trailer.Length != 5)
		{
			throw new InvalidDataException("Invalid item use response");
		}
		byte[] array = new byte[(checked(6 + affected.Count * 2 + entries.Count * 10) + trailer.Length + 7) / 8 * 8];
		array[0] = 1;
		array[1] = (byte)affected.Count;
		int num = 2;
		foreach (ushort item in affected)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), item);
			num += 2;
		}
		array[num++] = flag;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), value);
		num += 2;
		array[num++] = (byte)entries.Count;
		foreach (Entry entry in entries)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), entry.Id);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 2), entry.First);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 6), entry.Second);
			num += 10;
		}
		trailer.CopyTo(array.AsSpan(num));
		return array;
	}
}
