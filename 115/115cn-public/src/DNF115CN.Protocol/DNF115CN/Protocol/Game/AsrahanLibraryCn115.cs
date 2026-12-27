using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class AsrahanLibraryCn115
{
	public const ushort ProgressOpcode = 2528;

	public static byte[] Progress(int records, int primeval)
	{
		if (records < 0 || primeval < 0)
		{
			throw new ArgumentOutOfRangeException("records");
		}
		byte[] array = new byte[8];
		BinaryPrimitives.WriteInt32LittleEndian(array, records);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), primeval);
		return array;
	}
}
