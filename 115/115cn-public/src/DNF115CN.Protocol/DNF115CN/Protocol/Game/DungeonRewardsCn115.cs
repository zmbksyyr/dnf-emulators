using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DungeonRewardsCn115
{
	public sealed record FreeCard(byte Seat, uint Item, uint Count, byte[] Metadata);

	public sealed record AdditionalCard(byte Seat, uint Item, uint Count);

	public static FreeCard[] EnsureLeadingGoldPerSeat(IReadOnlyList<FreeCard> cards)
	{
		if (cards.Count == 0)
		{
			return Array.Empty<FreeCard>();
		}
		List<FreeCard> list = new List<FreeCard>(cards.Count + 8);
		for (byte b = 0; b < 8; b++)
		{
			bool flag = false;
			ulong num = 0uL;
			foreach (FreeCard card in cards)
			{
				if (card.Seat == b)
				{
					flag = true;
					uint item = card.Item;
					if (item <= 1)
					{
						num += card.Count;
					}
				}
			}
			if (flag)
			{
				list.Add(new FreeCard(b, 0u, (uint)Math.Min(num, 4294967295uL), new byte[21]));
				foreach (FreeCard card2 in cards)
				{
					bool flag2 = card2.Seat == b;
					if (flag2)
					{
						uint item = card2.Item;
						bool flag3 = item <= 1;
						flag2 = !flag3;
					}
					if (flag2)
					{
						list.Add(card2);
					}
				}
			}
		}
		return list.ToArray();
	}

	public static byte[] NoCardCompletion(uint kills, uint boss)
	{
		if (boss > kills)
		{
			throw new ArgumentOutOfRangeException("boss");
		}
		byte[] array = new byte[281];
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(119), kills - boss);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(131), boss);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(177), kills);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(265), -1);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(277), -1);
		return array;
	}

	public static byte[] Cards(byte[] template, uint kills, uint boss, uint price, IReadOnlyList<FreeCard> free, IReadOnlyList<AdditionalCard> additional)
	{
		byte[] array = FreeCards(template, kills, boss, free);
		if (((ReadOnlySpan<byte>)template.AsSpan(180, 8)).IndexOfAnyExcept((byte)0) >= 0 || additional.Any((AdditionalCard c) =>
		{
			bool flag = c.Seat >= 8;
			if (!flag)
			{
				uint item = c.Item;
				flag = ((item == 0 || item == uint.MaxValue) ? true : false);
			}
			return flag || c.Count == 0;
		}) || (from c in additional
			group c by c.Seat).Any((IGrouping<byte, AdditionalCard> g) => g.Count() > 255))
		{
			throw new InvalidDataException("Invalid CN additional card list");
		}
		int num = 147 + 29 * free.Count;
		byte[] array2 = new byte[checked(array.Length + additional.Count * 8)];
		array.AsSpan(0, num).CopyTo(array2);
		BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num), price);
		num += 4;
		byte seat;
		for (seat = 0; seat < 8; seat++)
		{
			AdditionalCard[] array3 = additional.Where((AdditionalCard c) => c.Seat == seat).ToArray();
			array2[num++] = checked((byte)array3.Length);
			AdditionalCard[] array4 = array3;
			foreach (AdditionalCard additionalCard in array4)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num), additionalCard.Item);
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num + 4), additionalCard.Count);
				num += 8;
			}
		}
		array.AsSpan(147 + 29 * free.Count + 12).CopyTo(array2.AsSpan(num));
		return array2;
	}

	public static byte[] FreeCards(byte[] template, uint kills, uint boss, IReadOnlyList<FreeCard> cards)
	{
		byte[] array = Common(template, kills, boss, 0u);
		if (((ReadOnlySpan<byte>)template.AsSpan(169, 7)).IndexOfAnyExcept((byte)0) >= 0 || cards.Any((FreeCard c) => c.Seat >= 8 || c.Item == uint.MaxValue || (c.Item != 0 && c.Count == 0) || c.Metadata.Length != 21) || (from c in cards
			group c by c.Seat).Any((IGrouping<byte, FreeCard> g) => g.Count() > 255))
		{
			throw new InvalidDataException("Invalid CN free card list");
		}
		byte[] array2 = new byte[checked(array.Length - 29 + 29 * cards.Count)];
		array.AsSpan(0, 139).CopyTo(array2);
		int num = 139;
		byte seat;
		for (seat = 0; seat < 8; seat++)
		{
			FreeCard[] array3 = cards.Where((FreeCard c) => c.Seat == seat).ToArray();
			array2[num++] = checked((byte)array3.Length);
			FreeCard[] array4 = array3;
			foreach (FreeCard freeCard in array4)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num), freeCard.Item);
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(num + 4), freeCard.Count);
				freeCard.Metadata.CopyTo(array2, num + 8);
				num += 29;
			}
		}
		array.AsSpan(176).CopyTo(array2.AsSpan(num));
		return array2;
	}

	public static byte[] Common(byte[] template, uint kills, uint boss, uint gold)
	{
		if (template.Length != 373 || template[139] != 1 || BinaryPrimitives.ReadUInt32LittleEndian(template.AsSpan(140)) != 0 || boss > kills)
		{
			throw new InvalidDataException("Unsupported free gold settlement shape");
		}
		byte[] array = template.ToArray();
		int[] array2 = new int[6] { 0, 4, 176, 210, 214, 218 };
		foreach (int start in array2)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(start), 0u);
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(119), kills - boss);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(131), boss);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(206), kills);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(144), gold);
		return array;
	}
}
