using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DungeonCardSelectionCn115
{
	public sealed record Item(uint Code, uint Count);

	public sealed record Member(byte Seat, bool FreeClaimed, bool PaidClaimed, bool Dead, Item[] Paid);

	public static byte[] Layout(IReadOnlyCollection<byte> seats)
	{
		if (seats.Any((byte s) => s >= 8) || seats.Distinct().Count() != seats.Count)
		{
			throw new InvalidDataException("Invalid card seats");
		}
		byte[] array = new byte[17]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0, 0
		};
		for (byte b = 0; b < 8; b++)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1 + b * 2), (ushort)(seats.Contains(b) ? 1 : ushort.MaxValue));
		}
		return array;
	}

	public static byte[] Selection(IReadOnlyCollection<Member> members, ushort? error = null)
	{
		if (members.Any((Member m) => m.Seat >= 8 || m.Paid.Length > 127 || m.Paid.Any(delegate(Item i)
		{
			uint code = i.Code;
			return ((code == 0 || code == uint.MaxValue) ? true : false) || i.Count == 0;
		}) || (m.PaidClaimed && !m.FreeClaimed)) || members.Select((Member m) => m.Seat).Distinct().Count() != members.Count)
		{
			throw new InvalidDataException("Invalid card selection");
		}
		int num = ((!error.HasValue) ? 1 : 3);
		byte[] array = new byte[num + 32 + members.Where((Member m) => m.PaidClaimed).Sum((Member m) => m.Paid.Length * 8)];
		if (!error.HasValue)
		{
			array[0] = 1;
		}
		else
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error.Value);
		}
		byte seat;
		for (seat = 0; seat < 8; seat++)
		{
			Member member = members.SingleOrDefault((Member m) => m.Seat == seat);
			array[num++] = (((object)member != null && member.FreeClaimed) ? seat : byte.MaxValue);
			array[num++] = (((object)member != null && member.PaidClaimed) ? seat : byte.MaxValue);
			Item[] array2 = (((object)member != null && member.PaidClaimed) ? member.Paid : Array.Empty<Item>());
			array[num++] = checked((byte)array2.Length);
			Item[] array3 = array2;
			foreach (Item item in array3)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), item.Code);
				BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 4), item.Count);
				num += 8;
			}
			array[num++] = ((member?.Dead ?? false) ? ((byte)1) : ((byte)0));
		}
		return array;
	}

	public static byte? FreeRequest(ReadOnlySpan<byte> plain)
	{
		int length = plain.Length;
		bool flag = ((length == 2 || length == 8) ? true : false);
		if (!flag || plain[0] != 0 || plain[1] >= 8 || plain.Slice(2).IndexOfAnyExcept((byte)0) >= 0)
		{
			return null;
		}
		return plain[1];
	}

	public static byte? PaidRequest(ReadOnlySpan<byte> plain)
	{
		int length = plain.Length;
		bool flag = ((length == 2 || length == 8) ? true : false);
		if (!flag || plain[0] != 1 || plain[1] >= 8 || plain.Slice(2).IndexOfAnyExcept((byte)0) >= 0)
		{
			return null;
		}
		return plain[1];
	}
}
