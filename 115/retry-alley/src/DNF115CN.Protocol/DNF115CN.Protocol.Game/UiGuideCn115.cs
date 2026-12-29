using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class UiGuideCn115
{
	public const ushort Command = 495;

	public const ushort Notification = 426;

	public static byte ParseCompleted(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8 || BinaryPrimitives.ReadUInt32LittleEndian(body) > 127 || body[4] != 1 || body.Slice(5).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported UI guide completion");
		}
		return body[0];
	}

	public static byte[] Build(IEnumerable<byte> completed, ReadOnlySpan<byte> trailer)
	{
		byte[] array = completed.Distinct().Order().ToArray();
		if (array.Any((byte f) => f > 127) || trailer.Length != 5)
		{
			throw new ArgumentException("Invalid UI guide state");
		}
		byte[] array2 = new byte[(1 + array.Length + 5 + 7) / 8 * 8];
		array2[0] = (byte)array.Length;
		array.CopyTo(array2, 1);
		trailer.CopyTo(array2.AsSpan(1 + array.Length));
		return array2;
	}
}
