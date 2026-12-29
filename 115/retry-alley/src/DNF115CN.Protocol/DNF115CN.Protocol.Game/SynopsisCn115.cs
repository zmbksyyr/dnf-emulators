using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class SynopsisCn115
{
	public const ushort Command = 2079;

	public const ushort Notification = 2310;

	public static int ReadId(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 5 && length != 8) || 1 == 0)
		{
			throw new InvalidDataException("Invalid synopsis request length");
		}
		return BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
	}

	public static byte[] Snapshot(IReadOnlyList<int> ids)
	{
		if (ids.Count > 32767 || ids.Any((int id) => id < 0))
		{
			throw new ArgumentOutOfRangeException("ids");
		}
		byte[] array = new byte[(3 + ids.Count * 4 + 7) / 8 * 8];
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(1), checked((short)ids.Count));
		for (int num = 0; num < ids.Count; num++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3 + num * 4), ids[num]);
		}
		return array;
	}
}
