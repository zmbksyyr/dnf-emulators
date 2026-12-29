using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class ArtifactAvatarCn115
{
	public const ushort Command = 1787;

	public static byte? Request(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body.Slice(8).IndexOfAnyExcept((byte)0) >= 0)
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4));
		if (num < 1 || num > 3)
		{
			return null;
		}
		return (byte)num;
	}

	public static byte[] Entity(ReadOnlySpan<byte> state, byte form, sbyte type)
	{
		if (state.Length != 164 || form > 3 || type < -1)
		{
			throw new ArgumentException("Invalid artifact avatar state");
		}
		byte[] array = state.ToArray();
		array[133] = form;
		array[134] = (byte)type;
		return array;
	}
}
