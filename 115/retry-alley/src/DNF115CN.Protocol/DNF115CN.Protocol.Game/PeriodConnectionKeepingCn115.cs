using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class PeriodConnectionKeepingCn115
{
	public const ushort Notification = 1753;

	public static byte[] Build(uint reachedWeeks, byte week, uint seconds, uint signedWeeks, uint claimedRewards)
	{
		byte[] array = new byte[ActivityEventCn115.Align(17, 16)];
		BinaryPrimitives.WriteUInt32LittleEndian(array, reachedWeeks);
		array[4] = week;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), seconds);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9), signedWeeks);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), claimedRewards);
		return array;
	}
}
