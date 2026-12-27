using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class AsrahanPreCn115
{
	public sealed record Information(int State, int Reason, int Countdown, byte UsedCoins, byte CoinLimit, int Retries, int DeadlineUnixSeconds, int Beast, int Growth, bool BossUnlocked, int[] InitialBosses, int[] CurrentBosses, int[] Memories, int[] ActiveMemories, int Weather, byte NativeState = 0);

	public sealed record Item(uint Id, uint Count, byte[] Metadata);

	public sealed record MemberReward(byte Seat, byte SpecialFlag, Item[][] Groups);

	public const ushort StartOpcode = 2145;

	public const ushort BeastOpcode = 2146;

	public const ushort WeatherOpcode = 2147;

	public const ushort InfoOpcode = 2432;

	public const ushort RewardOpcode = 2433;

	public const ushort BeastsOpcode = 2434;

	public const byte PartyMode = 21;

	public const byte PartyRoute = 38;

	public const ushort EntryCountsOpcode = 537;

	public const ushort RewardCountsOpcode = 1434;

	public static byte[] PartyCounters(IReadOnlyList<byte> remaining)
	{
		if (remaining.Count > 4)
		{
			throw new ArgumentException("At most four pre-raid counters");
		}
		byte[] array = new byte[4 + remaining.Count * 4];
		BinaryPrimitives.WriteInt32LittleEndian(array, remaining.Count);
		for (int i = 0; i < remaining.Count; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4 + i * 4), remaining[i]);
		}
		return array;
	}

	public static byte[] EntryCounts(int dungeon, byte remaining)
	{
		if (dungeon <= 0)
		{
			throw new ArgumentOutOfRangeException("dungeon");
		}
		byte[] array = new byte[6];
		BinaryPrimitives.WriteInt32LittleEndian(array, dungeon);
		array[5] = remaining;
		return array;
	}

	public static byte[] RewardCounts(int used)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(used, "used");
		byte[] array = new byte[28];
		array[0] = 1;
		array[1] = 11;
		array[14] = 1;
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(6), used);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(20), used);
		return array;
	}

	public static byte[] Info(Information value)
	{
		bool flag = value.State < 0 || value.Countdown < 0 || value.UsedCoins > value.CoinLimit || value.Retries < 0 || value.DeadlineUnixSeconds < 0 || value.Beast < 0 || value.Growth < 0;
		if (!flag)
		{
			int weather = value.Weather;
			bool flag2 = ((weather < 0 || weather > 5) ? true : false);
			flag = flag2;
		}
		if (flag || value.InitialBosses.Length != 5 || value.CurrentBosses.Length != 5 || value.Memories.Length != 5 || value.ActiveMemories.Length != 4 || value.InitialBosses.Concat(value.CurrentBosses).Concat(value.Memories).Concat(value.ActiveMemories)
			.Any((int v) => v < 0))
		{
			throw new ArgumentException("Invalid Asrahan Pre information");
		}
		byte[] body = new byte[132];
		Int(0, value.State);
		Int(4, value.Reason);
		Int(8, value.Countdown);
		body[32] = value.UsedCoins;
		body[33] = value.CoinLimit;
		Int(34, value.Retries);
		Int(38, value.DeadlineUnixSeconds);
		Int(42, value.Beast);
		Int(46, value.Growth);
		body[50] = (value.BossUnlocked ? ((byte)1) : ((byte)0));
		Keys(51, value.InitialBosses);
		Keys(71, value.CurrentBosses);
		Keys(91, value.Memories);
		Keys(111, value.ActiveMemories);
		Int(127, value.Weather);
		body[131] = value.NativeState;
		return body;
		void Int(int at, int v)
		{
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at), v);
		}
		void Keys(int at, int[] v)
		{
			for (int i = 0; i < v.Length; i++)
			{
				Int(at + 4 * i, v[i]);
			}
		}
	}

	public static byte[] Beasts(bool open, IReadOnlyList<int> ids)
	{
		if (ids.Count != 3 || ids.Any((int id) => id <= 0) || ids.Distinct().Count() != 3)
		{
			throw new ArgumentException("Invalid beast offer");
		}
		byte[] array = new byte[13]
		{
			open ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0
		};
		for (int num = 0; num < 3; num++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1 + 4 * num), ids[num]);
		}
		return array;
	}

	public static byte[] Rewards(uint milliseconds, IReadOnlyList<MemberReward> members)
	{
		int count = members.Count;
		bool flag = ((count < 1 || count > 4) ? true : false);
		if (flag || members.Any((MemberReward m) => m.Seat > 3 || m.Groups.Length != 6 || m.Groups.Any((Item[] g) => g.Length > 255 || g.Any((Item i) => i.Id == 0 || i.Count == 0 || i.Metadata.Length != 21))) || members.Select((MemberReward m) => m.Seat).Distinct().Count() != members.Count)
		{
			throw new ArgumentException("Invalid pre-raid rewards");
		}
		byte[] array = new byte[checked(5 + members.Count * 8 + members.Sum((MemberReward m) => m.Groups.Sum((Item[] g) => g.Length)) * 29)];
		BinaryPrimitives.WriteUInt32LittleEndian(array, milliseconds);
		array[4] = (byte)members.Count;
		int num = 5;
		foreach (MemberReward member in members)
		{
			array[num++] = member.Seat;
			array[num++] = member.SpecialFlag;
			Item[][] groups = member.Groups;
			foreach (Item[] array2 in groups)
			{
				array[num++] = checked((byte)array2.Length);
				Item[] array3 = array2;
				foreach (Item item in array3)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), item.Id);
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 4), item.Count);
					item.Metadata.CopyTo(array, num + 8);
					num += 29;
				}
			}
		}
		return array;
	}

	public static int ParseBeast(ReadOnlySpan<byte> body)
	{
		int num = ParseSelection(body);
		if (num <= 0)
		{
			throw new InvalidDataException("Invalid beast id");
		}
		return num;
	}

	public static int ParseWeather(ReadOnlySpan<byte> body)
	{
		int num = ParseSelection(body);
		if (num < 0 || num > 2)
		{
			throw new InvalidDataException("Invalid weather action");
		}
		return num;
	}

	private static int ParseSelection(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 5 || length == 16) ? true : false);
		if (!flag || body.Slice(5).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid Asrahan Pre request length/padding");
		}
		return BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
	}

	public static byte[] StartResponse(bool success, int error = 0, int[]? memberErrors = null, ushort commandError = 1)
	{
		if (success)
		{
			if (error != 0 || memberErrors != null)
			{
				throw new ArgumentException("Successful start has no errors");
			}
			return new byte[1] { 1 };
		}
		if (error <= 0 || commandError == 0 || (memberErrors != null && (error != 217 || memberErrors.Length != 4 || memberErrors.Any((int e) => e < 0))))
		{
			throw new ArgumentException("Invalid start errors");
		}
		byte[] array = new byte[23];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), commandError);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3), error);
		if (memberErrors != null)
		{
			for (int num = 0; num < 4; num++)
			{
				BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(7 + 4 * num), memberErrors[num]);
			}
		}
		return array;
	}

	public static byte[] WeatherResponse(bool success, int result, int action, int weather, ushort commandError = 1)
	{
		bool flag = action < 0 || action > (success ? 2 : 3);
		if (!flag)
		{
			bool flag2 = ((weather < 0 || weather > 5) ? true : false);
			flag = flag2;
		}
		if (flag || (!success && commandError == 0))
		{
			throw new ArgumentException("Invalid weather response");
		}
		int num = (success ? 1 : 3);
		byte[] array = new byte[num + 12];
		array[0] = (success ? ((byte)1) : ((byte)0));
		if (!success)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), commandError);
		}
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num), result);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 4), action);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 8), weather);
		return array;
	}
}
