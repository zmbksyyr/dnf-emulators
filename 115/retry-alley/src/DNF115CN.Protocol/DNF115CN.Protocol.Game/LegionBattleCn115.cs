using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class LegionBattleCn115
{
	public sealed record PhaseRequest(byte NativePrefix, ushort HpPerMille, ushort MpPerMille);

	public const ushort TimerNotification = 1474;

	public const ushort PhaseSynchronization = 2059;

	public static byte[] Timer(int seconds, DateTimeOffset enteredAt)
	{
		long num = enteredAt.ToUnixTimeSeconds();
		if (seconds <= 0 || seconds > 2147483 || num < 0 || num > uint.MaxValue)
		{
			throw new ArgumentOutOfRangeException("seconds");
		}
		byte[] array = new byte[8];
		checked
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array, (uint)seconds);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), (uint)num);
			return array;
		}
	}

	public static PhaseRequest ParsePhaseRequest(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8)
		{
			throw new InvalidDataException("Invalid legion phase synchronization extent");
		}
		return new PhaseRequest(body[0], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(3)));
	}

	public static byte[] PhaseAccepted()
	{
		return new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
	}
}
