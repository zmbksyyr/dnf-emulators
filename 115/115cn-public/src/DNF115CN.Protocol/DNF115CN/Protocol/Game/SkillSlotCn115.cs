using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class SkillSlotCn115
{
	public sealed record Move(byte Page, byte Source, byte Destination);

	public static Move Parse(ReadOnlySpan<byte> plain)
	{
		if (plain.Length != 16 || plain[0] > 1 || BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(3)) != -1 || plain.Slice(11).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported skill slot request");
		}
		return new Move(plain[0], plain[1], plain[2]);
	}

	public static byte[] Success(Move move, ReadOnlySpan<byte> trailer)
	{
		if (move.Page > 1 || trailer.Length != 5)
		{
			throw new ArgumentException("Invalid skill response");
		}
		byte[] array = new byte[16]
		{
			1,
			(byte)((move.Page == 0) ? 255 : move.Page),
			move.Source,
			move.Destination,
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
		trailer.CopyTo(array.AsSpan(4));
		return array;
	}
}
