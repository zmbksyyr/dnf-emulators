using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class SkyExplorationCn115
{
	public sealed record StartRequest(byte Opaque, byte RouteIndex);

	public sealed record AccelerateRequest(byte Opaque, uint Count);

	public const byte CommandCategory = 1;

	public const byte NotificationCategory = 0;

	public const ushort StartOpCode = 2425;

	public const ushort AccelerateOpCode = 2426;

	public const ushort RewardOpCode = 2427;

	public const ushort InfoOpCode = 2870;

	public const byte StateIdle = 0;

	public const byte StateExploring = 1;

	public const byte StateCompleted = 2;

	public const byte NoActiveRoute = byte.MaxValue;

	public const int MaxRoutes = 5;

	public const int MaxRewardItems = 5;

	public const int InfoPayloadLength = 19;

	public const int StartSuccessLength = 13;

	public const int AccelerateSuccessLength = 15;

	public const int RewardSuccessLength = 47;

	public const ushort ErrorMailboxOrBagFull = 1;

	public const ushort ErrorGeneral = 3;

	public const ushort ErrorInvalidState = 19;

	public const ushort ErrorInsufficientMaterials = 22;

	public const ushort ErrorAlreadyCompleted = 102;

	public const ushort ErrorRequirementNotMet = 252;

	public const ushort ErrorUnavailable = 341;

	public static StartRequest ParseStart(ReadOnlySpan<byte> body)
	{
		if (body.Length < 2)
		{
			throw new InvalidDataException($"Invalid C2425 sky exploration start length ({body.Length}B)");
		}
		return new StartRequest(body[0], body[1]);
	}

	public static AccelerateRequest ParseAccelerate(ReadOnlySpan<byte> body)
	{
		if (body.Length < 5)
		{
			throw new InvalidDataException($"Invalid C2426 sky exploration accelerate length ({body.Length}B)");
		}
		return new AccelerateRequest(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1, 4)));
	}

	public static byte[] BuildInfo(byte state, byte activeRoute, uint startUnixTime, uint accelCount, ReadOnlySpan<byte> weeklyFreeUsed)
	{
		byte[] array = new byte[19]
		{
			state, activeRoute, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2, 4), startUnixTime);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6, 4), accelCount);
		int num = Math.Min(5, weeklyFreeUsed.Length);
		if (num > 0)
		{
			weeklyFreeUsed.Slice(0, num).CopyTo(array.AsSpan(14, num));
		}
		return array;
	}

	public static byte[] BuildStartSuccess(byte routeIndex, uint startUnixTime)
	{
		byte[] array = new byte[13]
		{
			1, 0, 0, routeIndex, 0, 0, 0, 0, 0, 0,
			0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4, 4), startUnixTime);
		return array;
	}

	public static byte[] BuildAccelerateSuccess(uint usedCount, int reducedSeconds, uint remainingSeconds)
	{
		byte[] array = new byte[15]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3, 4), usedCount);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(7, 4), reducedSeconds);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(11, 4), remainingSeconds);
		return array;
	}

	public static byte[] BuildRewardSuccess(IReadOnlyList<(uint ItemId, uint Count)> rewards)
	{
		byte[] array = new byte[47];
		array[0] = 1;
		int num = Math.Min(5, rewards.Count);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3, 4), num);
		for (int i = 0; i < num; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7 + i * 4, 4), rewards[i].ItemId);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(27 + i * 4, 4), rewards[i].Count);
		}
		return array;
	}

	public static byte[] BuildFailure(ushort errorCode)
	{
		byte[] array = new byte[8] { 0, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1, 2), errorCode);
		return array;
	}
}
