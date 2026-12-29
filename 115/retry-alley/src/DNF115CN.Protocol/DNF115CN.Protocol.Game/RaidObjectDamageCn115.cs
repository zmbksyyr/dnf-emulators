using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class RaidObjectDamageCn115
{
	public sealed record Damage(byte NativePrefix, int Object, int Level, int Monster, long Total, int NativeTail);

	public const ushort ObjectDamage = 2305;

	public static Damage ParseDamage(ReadOnlySpan<byte> body)
	{
		if (body.Length < 25)
		{
			throw new InvalidDataException("Truncated raid object damage");
		}
		return new Damage(body[0], BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)), BinaryPrimitives.ReadInt64LittleEndian(body.Slice(13)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(21)));
	}
}
