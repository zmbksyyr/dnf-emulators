using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class BlackDiamondCn115
{
	public const byte PremiumType = 56;

	public static void WriteRosterFlag(Span<byte> tail, bool active)
	{
		if (tail.Length != 93)
			throw new ArgumentException("Invalid CN115 roster tail", nameof(tail));
		tail[23] = active ? (byte)1 : (byte)0;
	}

	public static byte[][] SelectionPrivileges(long remainingSeconds)
	{
		if (remainingSeconds <= 0)
		{
			return Array.Empty<byte[]>();
		}
		byte[] array = new byte[9] { 56, 0, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt64LittleEndian(array.AsSpan(1), remainingSeconds);
		return new byte[1][] { array };
	}

	public static byte[] Entity(ReadOnlySpan<byte> tail, bool active)
	{
		CreatureWorldCn115.Entry entry = CreatureWorldCn115.Read(tail);
		if (tail[8] != 0)
		{
			throw new InvalidDataException("Unsupported variable entity prefix");
		}
		byte[] array = tail.ToArray();
		array[41 + entry.Name.Length] = (active ? ((byte)1) : ((byte)0));
		return array;
	}
}
