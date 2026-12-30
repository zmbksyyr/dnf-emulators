using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class OdysseyProgressCn115
{
	public const ushort OpCode = 2850;

	public const int Capacity = 70;

	public static byte[] Build(IReadOnlyList<uint> completed)
	{
		if (completed.Count > 70 || completed.Any((uint id) => id == 0) || completed.Distinct().Count() != completed.Count)
		{
			throw new ArgumentException("Invalid Odyssey journal completion list");
		}
		byte[] array = new byte[280];
		for (int num = 0; num < completed.Count; num++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num * 4), completed[num]);
		}
		return array;
	}
}
