using System;

namespace DNF115CN.Protocol.Game;

public static class ExitSummaryCn115
{
	public const ushort OpCode = 2286;

	public const int StatisticsSize = 128;

	public static byte[] Success(ReadOnlySpan<byte> statistics)
	{
		if (statistics.Length != 128)
		{
			throw new ArgumentException("Exit statistics must be 128 bytes");
		}
		byte[] array = new byte[144];
		array[0] = 1;
		statistics.CopyTo(array.AsSpan(1));
		return array;
	}
}
