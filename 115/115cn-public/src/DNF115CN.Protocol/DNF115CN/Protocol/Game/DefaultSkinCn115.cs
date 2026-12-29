using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DefaultSkinCn115
{
	public const ushort OwnedNotification = 1545;

	public const ushort EquippedNotification = 1546;

	public static byte[] Owned(IReadOnlyList<uint> defaults, ReadOnlySpan<byte> trailer)
	{
		Validate(defaults, trailer);
		byte[] array = new byte[40];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), 3);
		for (int i = 0; i < defaults.Count; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3 + i * 8), defaults[i]);
		}
		trailer.CopyTo(array.AsSpan(29));
		return array;
	}

	public static byte[] Equipped(IReadOnlyList<uint> defaults, ReadOnlySpan<byte> trailer)
	{
		Validate(defaults, trailer);
		byte[] array = new byte[24];
		for (int i = 0; i < defaults.Count; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1 + i * 4), defaults[i]);
		}
		trailer.CopyTo(array.AsSpan(15));
		return array;
	}

	private static void Validate(IReadOnlyList<uint> defaults, ReadOnlySpan<byte> trailer)
	{
		if (defaults.Count != 3 || defaults.Any((uint id) => id == 0) || defaults.Distinct().Count() != 3 || trailer.Length != 5)
		{
			throw new ArgumentException("Expected three distinct PVF default skins and five opaque trailer bytes");
		}
	}
}
