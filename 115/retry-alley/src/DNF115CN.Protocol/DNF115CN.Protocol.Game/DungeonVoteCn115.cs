using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DungeonVoteCn115
{
	public const ushort ChoiceOpcode = 1992;

	public const ushort OpenOpcode = 2174;

	public const ushort UpdateOpcode = 2175;

	public static (bool Agree, int Kind) ParseChoice(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 6 || length == 16) ? true : false);
		if (!flag || body[1] > 1 || body.Slice(6).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid CN dungeon vote request");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(2));
		if ((uint)num > 1u)
		{
			throw new InvalidDataException("Unsupported vote kind");
		}
		return (Agree: body[1] != 0, Kind: num);
	}

	public static byte[] Open(int kind, int text, int nativeValue = 0)
	{
		bool flag = (uint)kind <= 1u;
		if (!flag || text < 0)
		{
			throw new ArgumentException("Invalid dungeon vote opening");
		}
		byte[] array = new byte[12];
		BinaryPrimitives.WriteInt32LittleEndian(array, kind);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), text);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), nativeValue);
		return array;
	}

	public static byte[] Update(int status, IReadOnlyList<int> seats)
	{
		bool flag = ((status < 0 || status > 5) ? true : false);
		if (flag || seats.Count > 8 || seats.Any((int s) => (s < 0 || s > 2) ? true : false))
		{
			throw new ArgumentException("Invalid dungeon vote update");
		}
		byte[] array = new byte[36];
		BinaryPrimitives.WriteInt32LittleEndian(array, status);
		for (int num = 0; num < seats.Count; num++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4 + num * 4), seats[num]);
		}
		return array;
	}
}
