using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class AttendanceDailyEventCn115
{
	public const ushort Notification = 1379;

	public const int Slots = 28;

	public const byte Reached = 1;

	public const byte Claimed = 2;

	public static byte[] Build(bool popup, uint attendedDays, ReadOnlySpan<byte> states)
	{
		if (attendedDays > 28 || states.Length > 28 || states.Length != attendedDays || states.IndexOfAnyExcept((byte)1, (byte)2) >= 0)
		{
			throw new ArgumentException("Invalid accumulated attendance state");
		}
		byte[] array = new byte[ActivityEventCn115.Align(33, 8)];
		array[0] = (popup ? ((byte)1) : ((byte)0));
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), attendedDays);
		states.CopyTo(array.AsSpan(5));
		return array;
	}
}
