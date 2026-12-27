using System;
using System.Buffers.Binary;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class FameStateCn115
{
	public const int EntityOffset = 146;

	public const int StatsOffset = 21;

	public const int RosterOffset = 68;

	public static byte[] Entity(byte[] state, uint fame)
	{
		return Write(state, 164, 146, fame);
	}

	public static byte[] Stats(byte[] state, uint fame)
	{
		return Write(state, 252, 21, fame);
	}

	public static byte[] Roster(byte[] tail, uint fame)
	{
		return Write(tail, 93, 68, fame);
	}

	private static byte[] Write(byte[] state, int length, int offset, uint fame)
	{
		if (state.Length != length)
		{
			throw new ArgumentException("Invalid CN115 state size", "state");
		}
		byte[] array = state.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(offset), fame);
		return array;
	}
}
