using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class SolidarisCn115
{
	public sealed record Ship(byte Type, int X, int Y, bool Yujin, bool Cleared);

	public sealed record Stage(int State, Ship?[] Ships);

	public sealed record Buff(int Level, int UseToken);

	public sealed record Snapshot(int State, int Result, int RemainingSeconds, int Native12, int Native16, int RetryDeadline, int Native24, ushort Deaths, ushort Coins, Stage[] Stages, Buff[] Buffs, int InitialBuff);

	public const ushort StartCommand = 2132;

	public const ushort BuffCommand = 2133;

	public const ushort StateNotification = 2416;

	public const int StateLength = 483;

	public static Snapshot Defaults()
	{
		return new Snapshot(14, 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<Stage>(), Enumerable.Repeat(new Buff(0, 0), 5).ToArray(), 0);
	}

	public static byte[] State(Snapshot value)
	{
		if (value.RemainingSeconds < 0 || value.Stages.Length > 11 || value.Stages.Any((Stage s) => s.Ships.Length != 3) || value.Buffs.Length != 5)
		{
			throw new ArgumentException("Invalid Solidaris state extent");
		}
		byte[] body = new byte[483];
		Write(0, value.State);
		Write(4, value.Result);
		Write(8, value.RemainingSeconds);
		Write(12, value.Native12);
		Write(16, value.Native16);
		Write(20, value.RetryDeadline);
		Write(24, value.Native24);
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(28), value.Deaths);
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(30), value.Coins);
		for (int num = 0; num < 11; num++)
		{
			int num2 = 32 + num * 37;
			Stage stage = ((num < value.Stages.Length) ? value.Stages[num] : null);
			Write(num2, stage?.State ?? 0);
			for (int num3 = 0; num3 < 3; num3++)
			{
				Ship ship = (((object)stage != null) ? stage.Ships[num3] : null);
				int num4 = num2 + 4 + num3 * 11;
				body[num4] = ship?.Type ?? 0;
				Write(num4 + 1, ship?.X ?? (-1));
				Write(num4 + 5, ship?.Y ?? (-1));
				body[num4 + 9] = ((ship?.Yujin ?? false) ? ((byte)1) : ((byte)0));
				body[num4 + 10] = ((ship?.Cleared ?? false) ? ((byte)1) : ((byte)0));
			}
		}
		for (int num5 = 0; num5 < 5; num5++)
		{
			Write(439 + num5 * 8, value.Buffs[num5].Level);
			Write(443 + num5 * 8, value.Buffs[num5].UseToken);
		}
		Write(479, value.InitialBuff);
		return body;
		void Write(int at, int n)
		{
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at), n);
		}
	}

	public static byte? ReadBuff(ReadOnlySpan<byte> body)
	{
		if (body.Length != 1)
		{
			return null;
		}
		return body[0];
	}

	public static byte[] BuffResult(int type)
	{
		byte[] array = new byte[5] { 1, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(1), type);
		return array;
	}

	public static byte[] StartFailure(ushort error, IReadOnlyList<int> actors)
	{
		if (actors.Count != 4)
		{
			throw new ArgumentException("Solidaris failure requires four actors");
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
