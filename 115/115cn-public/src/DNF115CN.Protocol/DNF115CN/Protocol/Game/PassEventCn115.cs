using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class PassEventCn115
{
	public readonly record struct Row(ushort Mission, uint Progress, bool Completed);

	public readonly record struct Claim(uint Event, bool All, byte Tier, uint Level);

	public const ushort StateNotification = 2996;

	public const ushort MissionNotification = 2997;

	public const ushort RewardNotification = 2998;

	public const ushort ClaimCommand = 2486;

	public const int DailyRows = 4;

	public const int WeeklyRows = 4;

	public const int SeasonRows = 10;

	public const int RepeatRows = 8;

	public static byte[] BuildState(uint eventId, byte tier, uint level, uint exp)
	{
		byte[] array = new byte[24];
		BinaryPrimitives.WriteUInt32LittleEndian(array, eventId);
		array[4] = 1;
		array[5] = tier;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), level);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(10), exp);
		return array;
	}

	public static byte[] BuildMissions(uint eventId, uint weekGained, uint cap, IReadOnlyList<Row> daily, IReadOnlyList<Row> repeat)
	{
		if (daily.Count > 4 || repeat.Count > 8)
		{
			throw new ArgumentException("Too many pass mission rows");
		}
		byte[] array = new byte[240];
		BinaryPrimitives.WriteUInt32LittleEndian(array, eventId);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), weekGained);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), cap);
		for (int i = 0; i < daily.Count; i++)
		{
			Span<byte> destination = array.AsSpan(12 + i * 8);
			BinaryPrimitives.WriteUInt16LittleEndian(destination, daily[i].Mission);
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(2), daily[i].Progress);
			if (daily[i].Completed)
			{
				destination[6] = (destination[7] = 1);
			}
		}
		for (int j = 0; j < repeat.Count; j++)
		{
			Span<byte> destination2 = array.AsSpan(156 + j * 10);
			BinaryPrimitives.WriteUInt16LittleEndian(destination2, repeat[j].Mission);
			BinaryPrimitives.WriteUInt64LittleEndian(destination2.Slice(2), repeat[j].Progress);
		}
		return array;
	}

	public static byte[] BuildRewards(uint eventId, ulong free, ulong paid)
	{
		byte[] array = new byte[32];
		BinaryPrimitives.WriteUInt32LittleEndian(array, eventId);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(4), free);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(12), paid);
		return array;
	}

	public static Claim ParseClaim(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if (length < 11 || length > 64)
		{
			throw new InvalidDataException($"Unsupported C2486 body length {body.Length}");
		}
		return new Claim(BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)), body[5] != 0, body[6], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7)));
	}

	public static byte[] BuildReply(bool granted)
	{
		return new byte[8]
		{
			granted ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0,
			0,
			0
		};
	}
}
