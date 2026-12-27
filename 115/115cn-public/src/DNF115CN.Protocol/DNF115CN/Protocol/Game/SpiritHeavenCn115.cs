using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class SpiritHeavenCn115
{
	public sealed record Cell(uint Monster, byte Kind, uint Passive, uint Reserved);

	public sealed record Reward(uint Item, uint Count);

	public sealed record Report(uint Remaining, uint Passive);

	public const ushort RoomsOpcode = 1476;

	public const ushort ResultOpcode = 1477;

	public const ushort TimerOpcode = 1474;

	public const ushort ReportOpcode = 1519;

	public static byte[] Rooms(IReadOnlyList<Cell> cells)
	{
		if (cells.Count != 25 || cells.Any((Cell c) => c.Kind > 2 || (c.Monster == 0 && (c.Kind != 0 || c.Passive != 0))))
		{
			throw new ArgumentException("Invalid Spirit Heaven grid");
		}
		byte[] array = new byte[4 + cells.Count * 13];
		BinaryPrimitives.WriteUInt32LittleEndian(array, checked((uint)cells.Count));
		for (int num = 0; num < cells.Count; num++)
		{
			Span<byte> destination = array.AsSpan(4 + num * 13);
			Cell cell = cells[num];
			BinaryPrimitives.WriteUInt32LittleEndian(destination, cell.Monster);
			destination[4] = cell.Kind;
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(5), cell.Passive);
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(9), cell.Reserved);
		}
		return array;
	}

	public static byte[] Result(byte status, byte rank, uint score, IReadOnlyList<Reward> rewards)
	{
		if (rank > 4 || rewards.Count > 255 || rewards.Any((Reward r) => r.Item == 0 || r.Count == 0))
		{
			throw new ArgumentException("Invalid Spirit Heaven result");
		}
		byte[] array = new byte[7 + rewards.Count * 8];
		array[0] = status;
		array[1] = rank;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), score);
		array[6] = checked((byte)rewards.Count);
		for (int num = 0; num < rewards.Count; num++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7 + num * 8), rewards[num].Item);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(11 + num * 8), rewards[num].Count);
		}
		return array;
	}

	public static byte[] Timer(uint seconds, uint extraSeconds)
	{
		if (seconds > 2147483 || extraSeconds > 2147483)
		{
			throw new ArgumentOutOfRangeException("seconds");
		}
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt32LittleEndian(array, seconds);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), extraSeconds);
		return array;
	}

	public static Report ParseReport(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8)
		{
			throw new InvalidDataException("Spirit Heaven report must contain two words");
		}
		return new Report(BinaryPrimitives.ReadUInt32LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)));
	}
}
