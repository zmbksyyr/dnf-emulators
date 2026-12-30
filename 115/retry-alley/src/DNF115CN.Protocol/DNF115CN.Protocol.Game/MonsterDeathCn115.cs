using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class MonsterDeathCn115
{
	public static byte[] Build(ushort monster, ReadOnlySpan<byte> trailer)
	{
		if (trailer.Length != 5)
		{
			throw new ArgumentException("Expected five trailer bytes");
		}
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt16LittleEndian(array, monster);
		array[6] = byte.MaxValue;
		trailer.CopyTo(array.AsSpan(9));
		return array;
	}

	public static ushort Parse(ReadOnlySpan<byte> plain)
	{
		if (plain.Length != 16 || plain.Slice(2, 4).IndexOfAnyExcept((byte)0) >= 0 || plain[6] != byte.MaxValue || plain[7] != 0 || plain[8] != 0 || plain[14] != 0 || plain[15] != 0)
		{
			throw new InvalidDataException("Unsupported notification38 drop or death form");
		}
		return BinaryPrimitives.ReadUInt16LittleEndian(plain);
	}
}
