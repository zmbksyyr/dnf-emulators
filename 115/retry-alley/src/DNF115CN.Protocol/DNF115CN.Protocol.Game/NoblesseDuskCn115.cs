using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class NoblesseDuskCn115
{
	public sealed record Grid(int Attribute, byte X, byte Y, bool Cleared);

	public sealed record Snapshot(int State, int Result, int RemainingSeconds, int Native12, int RetryDeadline, Grid[] Grids, int[] Buffs);

	public const ushort StartCommand = 2084;

	public const ushort StateNotification = 2317;

	public const int StateLength = 212;

	public static byte[] State(Snapshot value)
	{
		if (value.RemainingSeconds < 0 || value.Grids.Length > 16 || value.Buffs.Length > 16 || value.Grids.Any((Grid g) => g.Attribute < 0 || g.X == byte.MaxValue || g.Y == byte.MaxValue) || value.Grids.Select((Grid g) => (X: g.X, Y: g.Y)).Distinct().Count() != value.Grids.Length || value.Buffs.Any((int num5) => num5 <= 0) || value.Buffs.Distinct().Count() != value.Buffs.Length)
		{
			throw new ArgumentException("Invalid Noblesse Dusk state extent");
		}
		byte[] body = new byte[212];
		Write(0, value.State);
		Write(4, value.Result);
		Write(8, value.RemainingSeconds);
		Write(12, value.Native12);
		Write(16, value.RetryDeadline);
		for (int num = 0; num < 16; num++)
		{
			int num2 = 20 + num * 8;
			byte[] array = body;
			int num3 = num2 + 4;
			byte b;
			body[num2 + 5] = (b = byte.MaxValue);
			array[num3] = b;
			if (num < value.Grids.Length)
			{
				Grid grid = value.Grids[num];
				Write(num2, grid.Attribute);
				body[num2 + 4] = grid.X;
				body[num2 + 5] = grid.Y;
				body[num2 + 6] = (grid.Cleared ? ((byte)1) : ((byte)0));
			}
		}
		for (int num4 = 0; num4 < value.Buffs.Length; num4++)
		{
			Write(148 + num4 * 4, value.Buffs[num4]);
		}
		return body;
		void Write(int at, int n)
		{
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(at), n);
		}
	}

	public static byte[] StartFailure(ushort error, int native, IReadOnlyList<int> actors)
	{
		if (actors.Count != 4)
		{
			throw new ArgumentException("Dusk failure requires four actors");
		}
		byte[] array = new byte[23];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(3), native);
		for (int i = 0; i < 4; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(7 + i * 4), actors[i]);
		}
		return array;
	}
}
