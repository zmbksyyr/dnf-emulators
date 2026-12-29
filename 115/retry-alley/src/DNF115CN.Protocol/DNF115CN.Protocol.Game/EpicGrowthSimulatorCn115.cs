using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class EpicGrowthSimulatorCn115
{
	public readonly record struct Mission(uint Progress, bool Claimed);

	public readonly record struct Box(uint Clears, uint Fails, byte Next, uint Count);

	public sealed record State(uint Dungeon, uint Seals, byte Extractions, uint[] BuffExpiry, byte[] Purchases, uint BagCapacity, uint[] Equipment, uint[] Bag, uint[] BookClaimed, byte[] Book, Mission[] Missions, Box TreasureBox, uint OathLevel, uint OathExp, int SetPotion, int Set);

	public const uint Event = 2662u;

	public const ushort StateNotification = 2323;

	public const ushort InventoryNotification = 2324;

	public const ushort BookNotification = 2325;

	public const ushort MissionNotification = 2326;

	public const ushort TreasureBoxNotification = 3005;

	public const ushort OathNotification = 3006;

	public const int Length = 2060;

	public const int Slots = 11;

	public const int BagSlots = 60;

	public const int Sets = 12;

	public const int Missions = 41;

	public const int ShopTypes = 11;

	public const int ItemBytes = 20;

	public const int InventoryOffset = 80;

	public const int BookOffset = 1504;

	public const int MissionOffset = 1684;

	public const int BoxOffset = 2012;

	public const int OathOffset = 2044;

	public const uint Start = 1u;

	public const uint End = 2u;

	public const uint ExpandBag = 7u;

	public const uint FatigueBuff = 9u;

	public const uint SpeedBuff = 10u;

	public const uint ClaimMission = 11u;

	public const uint Extract = 12u;

	public const uint ClaimBook = 13u;

	public const uint Synthesize = 16u;

	public const uint OpenBox = 17u;

	public const uint Disjoint = 18u;

	public const uint ChangeSet = 19u;

	public const uint SetPotion = 20u;

	public const uint EpicStone = 21u;

	public const uint OathMemory = 22u;

	public const ushort InventoryFull = 118;

	public const ushort NotEnough = 286;

	public static byte[] Build(State state)
	{
		if (state.BuffExpiry.Length != 11 || state.Purchases.Length != 11 || state.Equipment.Length != 11 || state.Bag.Length != 60 || state.BookClaimed.Length != 12 || state.Book.Length != 132 || state.Missions.Length != 41 || state.BagCapacity > 60)
		{
			throw new ArgumentException("Invalid 2662 simulator state");
		}
		byte[] array = new byte[2060];
		Span<byte> destination = array.AsSpan();
		BinaryPrimitives.WriteUInt32LittleEndian(destination, state.Dungeon);
		BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(12), state.Seals);
		destination[24] = state.Extractions;
		for (int i = 0; i < 11; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(25 + 4 * i), state.BuffExpiry[i]);
			destination[69 + i] = state.Purchases[i];
		}
		BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(80), state.BagCapacity);
		for (int j = 0; j < 11; j++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(84 + 20 * j), state.Equipment[j]);
		}
		for (int k = 0; k < 60; k++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(304 + 20 * k), state.Bag[k]);
		}
		for (int l = 0; l < 12; l++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(1504 + 4 * l), state.BookClaimed[l]);
		}
		state.Book.CopyTo(destination.Slice(1552));
		for (int m = 0; m < 41; m++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(1684 + 8 * m), state.Missions[m].Progress);
			destination[1684 + 8 * m + 4] = (state.Missions[m].Claimed ? ((byte)1) : ((byte)0));
		}
		Span<byte> destination2 = destination.Slice(2012);
		BinaryPrimitives.WriteUInt32LittleEndian(destination2, state.TreasureBox.Clears);
		BinaryPrimitives.WriteUInt32LittleEndian(destination2.Slice(4), state.TreasureBox.Fails);
		destination2[8] = state.TreasureBox.Next;
		BinaryPrimitives.WriteUInt32LittleEndian(destination2.Slice(28), state.TreasureBox.Count);
		BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(2044), state.OathLevel);
		BinaryPrimitives.WriteUInt32LittleEndian(destination.Slice(2048), state.OathExp);
		BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(2052), state.SetPotion);
		BinaryPrimitives.WriteInt32LittleEndian(destination.Slice(2056), state.Set);
		return array;
	}

	public static byte[] Inventory(State state)
	{
		return Build(state)[80..1504];
	}

	public static byte[] Book(State state)
	{
		return Build(state)[1504..1684];
	}

	public static byte[] MissionList(State state)
	{
		return Build(state)[1684..2012];
	}

	public static byte[] TreasureBox(State state)
	{
		return Build(state)[2012..2044];
	}

	public static byte[] Oath(State state)
	{
		return Build(state)[2044..2052];
	}
}
