using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace DNF115CN.Protocol.Game;

public static class WhiteCloudCn115
{
	public sealed record Snapshot(int State, int Result, byte Native8, int RemainingSeconds, int Native13, int Native17, int RetryDeadline, uint[] Defeated, uint[] Squadrons, int Gauge, short X, short Y, byte Difficulty);

	public sealed record DeathReport(byte Native0, (uint Monster, uint Count)[] Deaths);

	public sealed record MissionReward(byte Kind, int Value, int Count);

	public sealed record Mission(int Id, int State, int Count, MissionReward[] Rewards);

	public const ushort StartCommand = 2130;

	public const ushort DeathCommand = 2131;

	public const ushort StateNotification = 2414;

	public const ushort MissionNotification = 2415;

	public const int StateLength = 90;

	public const int DeathLength = 81;

	public static Snapshot Defaults()
	{
		return new Snapshot(14, 0, 0, 0, 0, 0, 0, Array.Empty<uint>(), Array.Empty<uint>(), 0, -1, 0, 5);
	}

	public static byte[] State(Snapshot value)
	{
		if (value.RemainingSeconds < 0 || value.Gauge < 0 || value.Defeated.Length > 10 || value.Squadrons.Length > 4)
		{
			throw new ArgumentException("Invalid White Cloud state extent");
		}
		byte[] body = new byte[90];
		Write(0, value.State);
		Write(4, value.Result);
		body[8] = value.Native8;
		Write(9, value.RemainingSeconds);
		Write(13, value.Native13);
		Write(17, value.Native17);
		Write(21, value.RetryDeadline);
		for (int i = 0; i < value.Defeated.Length; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(25 + i * 4), value.Defeated[i]);
		}
		for (int j = 0; j < value.Squadrons.Length; j++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(65 + j * 4), value.Squadrons[j]);
		}
		Write(81, value.Gauge);
		BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(85), value.X);
		BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(87), value.Y);
		body[89] = value.Difficulty;
		return body;
		void Write(int at, int n)
		{
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at), n);
		}
	}

	public static DeathReport? ReadDeaths(ReadOnlySpan<byte> body)
	{
		if (body.Length != 81)
		{
			return null;
		}
		List<(uint, uint)> list = new List<(uint, uint)>();
		HashSet<uint> hashSet = new HashSet<uint>();
		for (int i = 0; i < 10; i++)
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1 + i * 8));
			uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5 + i * 8));
			if (num != 0 || num2 != 0)
			{
				if (num == 0 || num2 == 0 || !hashSet.Add(num))
				{
					return null;
				}
				list.Add((num, num2));
			}
		}
		return new DeathReport(body[0], list.ToArray());
	}

	public static byte[] MissionState(Mission value)
	{
		if (value.Rewards.Length > 2 || value.Count < 0)
		{
			throw new ArgumentException("Invalid White Cloud mission extent");
		}
		byte[] array = new byte[30];
		BinaryPrimitives.WriteInt32LittleEndian(array, value.Id);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), value.State);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), value.Count);
		for (int i = 0; i < value.Rewards.Length; i++)
		{
			int num = 12 + i * 9;
			MissionReward missionReward = value.Rewards[i];
			array[num] = missionReward.Kind;
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 1), missionReward.Value);
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(num + 5), missionReward.Count);
		}
		return array;
	}

	public static byte[] StartFailure(ushort error, IReadOnlyList<int> actors)
	{
		if (actors.Count != 4)
		{
			throw new ArgumentException("White Cloud failure requires four actors");
		}
		byte[] array = new byte[19];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		for (int i = 0; i < 4; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3 + i * 4), actors[i]);
		}
		return array;
	}
}
