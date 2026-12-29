using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RaidAuctionCn115
{
	public sealed record Request(bool Quick, int Amount);

	public sealed record Item(uint Id, uint Count, byte NativeType, byte NativeFlag, byte NativeIndex, byte[] Core, byte NativeTail);

	public sealed record Member(ushort Actor, bool Participating, bool NativeFlag, byte NativeIndex);

	public const ushort Bid = 1902;

	public const ushort Start = 2059;

	public const ushort Preview = 2060;

	public const ushort Members = 2061;

	public static Request ParseBid(ReadOnlySpan<byte> plain)
	{
		if (plain.Length != 16 || plain[0] > 1)
		{
			throw new InvalidDataException("Invalid raid bid");
		}
		return new Request(plain[0] == 0, BinaryPrimitives.ReadInt32LittleEndian(plain.Slice(1)));
	}

	public static byte[] EncodePreview(IReadOnlyList<Item> items)
	{
		if (items.Count > 255)
		{
			throw new ArgumentException("Excessive auction items");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(items.Count);
		foreach (Item item in items)
		{
			uint id = item.Id;
			bool flag = ((id == 0 || id == uint.MaxValue) ? true : false);
			bool flag2 = flag || item.Count == 0;
			if (!flag2)
			{
				int num = item.Core.Length;
				bool flag3 = ((num == 0 || num == 212) ? true : false);
				flag2 = !flag3;
			}
			if (flag2 || (item.Core.Length == 212 && BinaryPrimitives.ReadUInt32LittleEndian(item.Core.AsSpan(2)) != item.Id))
			{
				throw new ArgumentException("Auction preview instance differs from its item");
			}
			binaryWriter.Write(item.Id);
			binaryWriter.Write(item.Count);
			binaryWriter.Write(item.NativeType);
			binaryWriter.Write(item.NativeFlag);
			binaryWriter.Write(item.NativeIndex);
			binaryWriter.Write((item.Core.Length == 212) ? ((byte)1) : ((byte)0));
			binaryWriter.Write(item.Core);
			binaryWriter.Write(item.NativeTail);
		}
		return memoryStream.ToArray();
	}

	public static byte[] EncodeStart(uint item, int nativeValue, int minimum)
	{
		bool flag = ((item == 0 || item == uint.MaxValue) ? true : false);
		if (flag || minimum < 1)
		{
			throw new ArgumentException("Invalid auction start");
		}
		byte[] array = new byte[12];
		BinaryPrimitives.WriteUInt32LittleEndian(array, item);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(4), nativeValue);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), minimum);
		return array;
	}

	public static byte[] EncodeMembers(IReadOnlyList<Member> members)
	{
		if (members.Count > 64 || members.Select((Member m) => m.Actor).Distinct().Count() != members.Count)
		{
			throw new ArgumentException("Invalid auction members");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(members.Count);
		foreach (Member member in members)
		{
			binaryWriter.Write(member.Actor);
			binaryWriter.Write(member.Participating);
			binaryWriter.Write(member.NativeFlag);
			binaryWriter.Write(member.NativeIndex);
		}
		return memoryStream.ToArray();
	}

	public static byte[] EncodeUpdate(ushort actor, byte[] name, byte index, int nativeA, int nativeB, int price, byte status, int remainingMilliseconds)
	{
		if (name.Length > 255 || ((ReadOnlySpan<byte>)name).Contains((byte)0) || price < 0 || status > 2 || remainingMilliseconds < 0)
		{
			throw new ArgumentException("Invalid auction update");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write(actor);
		binaryWriter.Write((uint)name.Length);
		binaryWriter.Write(name);
		binaryWriter.Write(index);
		binaryWriter.Write(nativeA);
		binaryWriter.Write(nativeB);
		binaryWriter.Write(price);
		binaryWriter.Write(status);
		binaryWriter.Write(remainingMilliseconds);
		return memoryStream.ToArray();
	}
}
