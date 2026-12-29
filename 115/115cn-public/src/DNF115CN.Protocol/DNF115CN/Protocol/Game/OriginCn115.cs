using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class OriginCn115
{
	public enum InfoType : byte
	{
		Refresh = 0,
		Reset = 1,
		Moved = 3,
		Cleared = 4,
		Contracted = 5,
		None = 11
	}

	public sealed record Info(short[] Slots, uint Soul, sbyte SelectCount, short MasteryCard, sbyte Remain, bool Kept, sbyte KeptSolidarity, sbyte DailyUsed, sbyte WeeklyUsed, sbyte Cycle, short Solidarity, uint CurrentGreed, uint NextGreed, uint Floors, InfoType Type);

	public const ushort InfoOpcode = 2925;

	public const ushort OfferOpcode = 2926;

	public const ushort ReachOpcode = 2927;

	public const ushort SelectContractOpcode = 2433;

	public const ushort SelectRewardOpcode = 2434;

	public const int Renew = 1;

	public const int Settle = 2;

	public const ushort NoShowing = 19;

	public const ushort NotShown = 21;

	public const ushort RewardFailed = 1;

	public const ushort WrongPlace = 18;

	public static byte[] Build(Info info)
	{
		if (info.Slots.Length != 4)
		{
			throw new ArgumentException("N2925 has four contract slots");
		}
		byte[] array = new byte[42];
		for (int i = 0; i < 4; i++)
		{
			BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(i * 2), info.Slots[i]);
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(14), info.Soul);
		array[18] = (byte)info.SelectCount;
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(19), info.MasteryCard);
		array[21] = (byte)info.Remain;
		array[22] = (info.Kept ? ((byte)1) : ((byte)0));
		array[23] = (byte)info.KeptSolidarity;
		array[24] = (byte)info.DailyUsed;
		array[25] = (byte)info.WeeklyUsed;
		array[26] = (byte)info.Cycle;
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(27), info.Solidarity);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(29), info.CurrentGreed);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(33), info.NextGreed);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(37), info.Floors);
		array[41] = (byte)info.Type;
		return array;
	}

	public static byte[] Offer(IReadOnlyList<short> cards)
	{
		int count = cards.Count;
		bool flag = ((count < 1 || count > 4) ? true : false);
		if (flag || cards.Any((short c) => c <= 0))
		{
			throw new ArgumentException("N2926 offers one to four cards");
		}
		byte[] array = new byte[9];
		for (int num = 0; num < 4; num++)
		{
			BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(num * 2), (short)((num < cards.Count) ? cards[num] : (-1)));
		}
		array[8] = (byte)cards.Count;
		return array;
	}

	public static byte[] Reach(uint baseCoins, uint keep, uint settle, uint soulGauge, byte last = 0)
	{
		byte[] array = new byte[17];
		BinaryPrimitives.WriteUInt32LittleEndian(array, baseCoins);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), keep);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(8), settle);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(12), soulGauge);
		array[16] = last;
		return array;
	}

	public static int ParseChoice(ReadOnlySpan<byte> plain)
	{
		int length = plain.Length;
		bool flag = ((length == 5 || length == 8 || length == 16) ? true : false);
		if (!flag || plain.Slice(5).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid Tower of Origin choice body");
		}
		return BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(1));
	}

	public static byte[] Success(uint value)
	{
		byte[] array = new byte[5] { 1, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), value);
		return array;
	}

	public static byte[] RewardSuccess(uint type, IReadOnlyList<(uint Item, uint Count)> items)
	{
		if (items.Count > 3)
		{
			throw new ArgumentException("S2434 carries at most three rewards");
		}
		byte[] array = new byte[29];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), type);
		for (int i = 0; i < items.Count; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5 + i * 8), items[i].Item);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9 + i * 8), items[i].Count);
		}
		return array;
	}

	public static byte[] Failure(ushort code)
	{
		byte[] array = new byte[3];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}
}
