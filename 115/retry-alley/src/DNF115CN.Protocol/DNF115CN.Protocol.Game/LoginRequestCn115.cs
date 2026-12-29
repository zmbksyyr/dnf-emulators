using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class LoginRequestCn115
{
	public sealed record Prefix(byte[] Identity, byte Flag, byte[] PlatformData, byte[] Remaining);

	public static Prefix Parse(byte[] plain)
	{
		ArgumentNullException.ThrowIfNull(plain, "plain");
		int offset = 0;
		byte[] array = String(64);
		if (array.Length == 0)
		{
			throw new InvalidDataException("Missing login identity field");
		}
		byte flag = Take(1)[0];
		byte[] platformData = String(4096);
		return new Prefix(array, flag, platformData, plain.AsSpan(offset).ToArray());
		byte[] String(int limit)
		{
			uint num = BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
			if (num > limit)
			{
				throw new InvalidDataException("Excessive login request field");
			}
			return Take((int)num);
		}
		byte[] Take(int size)
		{
			if (size > plain.Length - offset)
			{
				throw new InvalidDataException("Truncated login request");
			}
			byte[] result = plain.AsSpan(offset, size).ToArray();
			offset += size;
			return result;
		}
	}
}
