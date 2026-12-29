using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class LegacyHellCn115
{
	public sealed record Apc(uint Template, uint Level);

	public const ushort PreloadOpcode = 666;

	public const ushort ClearedOpcode = 777;

	public static byte[] Preload(IReadOnlyList<Apc> rows)
	{
		if (rows.Count > 255 || rows.Any(delegate(Apc r)
		{
			bool flag = r.Template == 0;
			if (!flag)
			{
				uint level = r.Level;
				bool flag2 = ((level > 255 || level == 0) ? true : false);
				flag = flag2;
			}
			return flag;
		}))
		{
			throw new ArgumentException("Invalid Hell APC preload");
		}
		byte[] array = new byte[4 + 8 * rows.Count];
		BinaryPrimitives.WriteUInt32LittleEndian(array, (uint)rows.Count);
		for (int num = 0; num < rows.Count; num++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4 + 8 * num), rows[num].Template);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8 + 8 * num), rows[num].Level);
		}
		return array;
	}

	public static byte[] Entry(byte[] envelope, byte x, byte y, byte mode)
	{
		if ((uint)(mode - 1) > 1u)
		{
			throw new ArgumentOutOfRangeException("mode");
		}
		byte[] array = ArbitratorCn115.EntryInfo(envelope, x, y);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(14), mode);
		return array;
	}
}
