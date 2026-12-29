using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class KnightShieldsCn115
{
	public const ushort Favorites = 649;

	public const ushort Snapshot = 567;

	public const byte SelectionSpace = 33;

	public const byte CatalogueSpace = 34;

	public const byte Job = 12;

	public const short EquipmentSlot = 24;

	public static uint[] Parse(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if (length != 20 && length != 24)
		{
			throw new InvalidDataException("Expected five shield selections");
		}
		for (int i = 20; i < length; i++)
		{
			if (body[i] != 0)
			{
				throw new InvalidDataException("Nonzero shield selection padding");
			}
		}
		uint[] array = new uint[5];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(i * 4));
		}
		return array;
	}

	public static byte[] State(IReadOnlyList<uint> ids, bool success = false, byte opaque = 0)
	{
		if (ids.Count != 5 || ids.Any((uint i) => i > int.MaxValue))
		{
			throw new ArgumentException("Invalid shield selections");
		}
		byte[] array = new byte[24];
		int num = (success ? 2 : 0);
		if (success)
		{
			array[0] = 1;
			array[1] = opaque;
		}
		for (int num2 = 0; num2 < 5; num2++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 4 * num2), ids[num2]);
		}
		return array;
	}

	public static byte[] Failure(ushort code = 5)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}

	public static bool IsSelection(byte space)
	{
		if ((uint)(space - 33) <= 1u)
		{
			return true;
		}
		return false;
	}
}
