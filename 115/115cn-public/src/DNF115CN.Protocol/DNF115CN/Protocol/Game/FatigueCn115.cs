using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class FatigueCn115
{
	public const ushort Notification = 36;

	public const int RosterRemainingOffset = 84;

	public static byte[] Roster(byte[] tail, ushort remaining, ushort bonusRemaining = 0)
	{
		if (tail.Length != 93)
		{
			throw new ArgumentException("Invalid CN115 roster tail", "tail");
		}
		byte[] array = tail.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(84), remaining);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(86), bonusRemaining);
		return array;
	}

	public static byte[] Selection(ReadOnlySpan<byte> prefix, ushort used, ushort limit)
	{
		if (prefix.Length != 17 || prefix[0] != 1 || used > limit)
		{
			throw new InvalidDataException("Invalid selection fatigue prefix");
		}
		byte[] array = prefix.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(11), used);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(13), limit);
		return array;
	}

	public static byte[] Project(ReadOnlySpan<byte> envelope, ushort used, ushort limit)
	{
		if (envelope.Length < 10 || used > limit)
		{
			throw new InvalidDataException("Invalid fatigue balance/envelope");
		}
		byte[] array = envelope.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(array, used);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), limit);
		return array;
	}
}
