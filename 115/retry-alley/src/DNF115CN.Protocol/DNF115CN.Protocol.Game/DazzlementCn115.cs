using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DazzlementCn115
{
	public sealed record Item(uint Id, uint Count);

	public sealed record Slot(bool Claimed, bool Open, uint Item, uint Count);

	public sealed record Choice(int Index, uint Item);

	public sealed record Bound(byte[] Name, byte Value);

	public const ushort InfoOpcode = 1593;

	public const ushort ResultOpcode = 1595;

	public const ushort ClaimOpcode = 1584;

	public const ushort RosterOpcode = 1596;

	public const int RosterLimit = 5;

	public static byte[] Info(uint cleared, bool previousWeek, IReadOnlyList<Slot> slots, IReadOnlyList<Item> stash, byte reservedState = 0, uint reservedValue = 0u)
	{
		if (cleared > 7 || slots.Count != 4 || stash.Count > 21 || stash.Any((Item i) => i.Id == 0 != (i.Count == 0)) || slots.Any((Slot s) => s.Item == 0 && s.Count != 0))
		{
			throw new ArgumentException("Invalid Dazzlement state");
		}
		byte[] array = new byte[54 + stash.Count * 8];
		array[0] = 3;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), cleared);
		array[5] = reservedState;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(6), reservedValue);
		array[10] = (previousWeek ? ((byte)1) : ((byte)0));
		array[11] = 4;
		for (int num = 0; num < slots.Count; num++)
		{
			Slot slot = slots[num];
			int num2 = 12 + num * 10;
			array[num2] = (slot.Claimed ? ((byte)1) : ((byte)0));
			array[num2 + 1] = (slot.Open ? ((byte)1) : ((byte)0));
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 2), slot.Item);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num2 + 6), slot.Count);
		}
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(52), (ushort)stash.Count);
		for (int num3 = 0; num3 < stash.Count; num3++)
		{
			Write(array.AsSpan(54 + num3 * 8), stash[num3]);
		}
		return array;
	}

	public static byte[] Result(uint milliseconds, uint floor, IReadOnlyList<Item> rewards)
	{
		bool flag = ((floor < 1 || floor > 7) ? true : false);
		if (flag || rewards.Count > 5 || rewards.Any((Item r) => r.Id == 0 || r.Count == 0))
		{
			throw new ArgumentException("Invalid Dazzlement result");
		}
		byte[] array = new byte[9 + rewards.Count * 8];
		BinaryPrimitives.WriteUInt32LittleEndian(array, milliseconds);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), floor);
		array[8] = (byte)rewards.Count;
		for (int num = 0; num < rewards.Count; num++)
		{
			Write(array.AsSpan(9 + num * 8), rewards[num]);
		}
		return array;
	}

	public static byte[] Roster(IReadOnlyList<Bound> characters)
	{
		if (characters.Count > 5 || characters.Select((Bound c) => Convert.ToHexString(c.Name)).Distinct().Count() != characters.Count)
		{
			throw new ArgumentException("Invalid Dazzlement roster");
		}
		using MemoryStream memoryStream = new MemoryStream();
		memoryStream.WriteByte((byte)characters.Count);
		Span<byte> span = stackalloc byte[4];
		foreach (Bound character in characters)
		{
			byte[] name = character.Name;
			int num = name.Length;
			bool flag = ((num >= 100 || num == 0) ? true : false);
			if (flag || ((ReadOnlySpan<byte>)name).Contains((byte)0))
			{
				throw new ArgumentException("Invalid Dazzlement roster name");
			}
			BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)name.Length);
			memoryStream.Write(span);
			memoryStream.Write(name);
			memoryStream.WriteByte(character.Value);
		}
		return memoryStream.ToArray();
	}

	public static Choice[] ParseClaim(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 33 || length == 48) ? true : false);
		if (!flag || body[0] != 4 || body.Slice(33).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid Dazzlement claim");
		}
		Choice[] array = new Choice[4];
		for (int i = 0; i < 4; i++)
		{
			array[i] = new Choice(BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1 + i * 8)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5 + i * 8)));
		}
		if (array.Any(delegate(Choice c)
		{
			int index = c.Index;
			return (index < -1 || index >= 21) ? true : false;
		}))
		{
			throw new InvalidDataException("Invalid Dazzlement stash index");
		}
		return array;
	}

	private static void Write(Span<byte> target, Item item)
	{
		BinaryPrimitives.WriteUInt32LittleEndian(target, item.Id);
		BinaryPrimitives.WriteUInt32LittleEndian(target.Slice(4), item.Count);
	}
}
