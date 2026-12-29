using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class GraveCn115
{
	public sealed record Character(byte[] Name, byte Best);

	public sealed record Item(uint Id, uint Count);

	public const ushort InfoOpcode = 2044;

	public const ushort ClearOpcode = 2045;

	public const ushort RetreatOpcode = 1893;

	public const ushort ResultOpcode = 1894;

	public static byte[] Info(IReadOnlyList<Character> characters, ushort coins, byte reservedState = 0)
	{
		if (characters.Count > 6 || characters.Any((Character c) => c.Best > 100) || characters.Select((Character c) => Convert.ToHexString(c.Name)).Distinct().Count() != characters.Count)
		{
			throw new ArgumentException("Invalid Grave roster");
		}
		byte[] array = new byte[243];
		for (int num = 0; num < characters.Count; num++)
		{
			Name(array.AsSpan(num * 40, 30), characters[num].Name);
			array[num * 40 + 37] = characters[num].Best;
		}
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(240), coins);
		array[242] = reservedState;
		return array;
	}

	public static byte[] Clear(byte[] name, byte cleared, byte best, ushort coins, IReadOnlyList<Item> gained)
	{
		if (cleared > 100 || best < cleared || best > 100 || gained.Count > 3 || gained.Any(delegate(Item i)
		{
			bool flag = i.Id == 0;
			if (!flag)
			{
				uint count = i.Count;
				bool flag2 = ((count > 65535 || count == 0) ? true : false);
				flag = flag2;
			}
			return flag;
		}))
		{
			throw new ArgumentException("Invalid Grave floor result");
		}
		byte[] array = new byte[60];
		Name(array.AsSpan(0, 30), name);
		array[36] = cleared;
		array[37] = best;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(40), coins);
		for (int num = 0; num < gained.Count; num++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(42 + 4 * num), gained[num].Id);
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(54 + 2 * num), (ushort)gained[num].Count);
		}
		return array;
	}

	public static byte[] Result(IReadOnlyList<Item?> milestones)
	{
		if (milestones.Count > 6 || milestones.Any((Item i) => (object)i != null && (i.Id == 0 || i.Count == 0)))
		{
			throw new ArgumentException("Invalid Grave milestones");
		}
		byte[] array = new byte[55];
		array[0] = 1;
		for (int num = 0; num < 6; num++)
		{
			int num2 = 1 + 9 * num;
			array[num2] = byte.MaxValue;
			if (num < milestones.Count)
			{
				Item item = milestones[num];
				if ((object)item != null)
				{
					array[num2] = (byte)num;
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 1), item.Id);
					BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 5), item.Count);
				}
			}
		}
		return array;
	}

	public static byte ParseResultRequest(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 1 || length == 16) ? true : false);
		if (!flag || body.Slice(1).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid Grave result request");
		}
		return body[0];
	}

	private static void Name(Span<byte> destination, byte[] name)
	{
		if (name.Length == 0 || ((ReadOnlySpan<byte>)name).Contains((byte)0) || name.Length > destination.Length)
		{
			throw new ArgumentException("Invalid Grave character name");
		}
		name.CopyTo(destination);
	}
}
