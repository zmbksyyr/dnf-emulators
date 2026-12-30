using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class AccountSingleDungeonCn115
{
	public sealed record Bound(uint Group, byte[] Name);

	public const ushort Opcode = 1615;

	public static byte[] Info(IReadOnlyList<Bound> rows)
	{
		if (rows.Count > 65535 || rows.Any(delegate(Bound r)
		{
			bool flag = r.Group == 0;
			if (!flag)
			{
				int num2 = r.Name.Length;
				bool flag2 = ((num2 > 29 || num2 == 0) ? true : false);
				flag = flag2;
			}
			return flag || ((ReadOnlySpan<byte>)r.Name).Contains((byte)0);
		}))
		{
			throw new ArgumentException("Invalid account single-dungeon roster");
		}
		byte[] array = new byte[2 + rows.Sum((Bound r) => 14 + r.Name.Length)];
		BinaryPrimitives.WriteUInt16LittleEndian(array, (ushort)rows.Count);
		int num = 2;
		foreach (Bound row in rows)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), row.Group);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 6), (uint)row.Name.Length);
			row.Name.CopyTo(array, num + 10);
			num += 14 + row.Name.Length;
		}
		return array;
	}
}
