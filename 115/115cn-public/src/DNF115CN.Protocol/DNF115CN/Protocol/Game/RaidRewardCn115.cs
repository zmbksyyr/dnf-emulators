using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class RaidRewardCn115
{
	public sealed record Item(byte ListType, uint Id, ushort Count, byte Special, uint Value, int Upgrade, byte[] Extension);

	public sealed record Member(ushort Actor, byte NativeFlag, byte[] Name, byte Card, Item[] Items);

	public const ushort Notification = 587;

	public static Item FromInstance(uint id, uint count, ReadOnlySpan<byte> core, byte special = 0, int upgrade = 0)
	{
		bool flag = core.Length != 212;
		if (!flag)
		{
			bool flag2 = ((id == 0 || id == uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag || BinaryPrimitives.ReadUInt32LittleEndian(core.Slice(2)) != id || count == 0)
		{
			throw new InvalidDataException("Raid reward instance identity mismatch");
		}
		return new Item(0, id, checked((ushort)count), special, BinaryPrimitives.ReadUInt32LittleEndian(core.Slice(6)), upgrade, core.Slice(154, 21).ToArray());
	}

	public static byte[] Encode(byte category, int nativeValue, IReadOnlyList<Member> members)
	{
		if (category > 13 || members.Count > 255 || members.Select((Member m) => m.Actor).Distinct().Count() != members.Count)
		{
			throw new ArgumentException("Invalid raid reward category or members");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(category);
		binaryWriter.Write(nativeValue);
		binaryWriter.Write(checked((byte)members.Count));
		foreach (Member member in members)
		{
			if (member.Name.Length > 255 || ((ReadOnlySpan<byte>)member.Name).Contains((byte)0) || member.Items.Length > 255)
			{
				throw new ArgumentException("Invalid raid reward member");
			}
			binaryWriter.Write(member.Actor);
			binaryWriter.Write(member.NativeFlag);
			binaryWriter.Write((uint)member.Name.Length);
			binaryWriter.Write(member.Name);
			binaryWriter.Write(member.Card);
			binaryWriter.Write((byte)member.Items.Length);
			Item[] items = member.Items;
			foreach (Item item in items)
			{
				uint id = item.Id;
				bool flag = ((id == 0 || id == uint.MaxValue) ? true : false);
				if (flag || item.Count == 0 || item.Extension.Length != 21)
				{
					throw new ArgumentException("Invalid compact raid reward");
				}
				binaryWriter.Write(item.ListType);
				binaryWriter.Write(item.Id);
				binaryWriter.Write(item.Count);
				binaryWriter.Write(item.Special);
				binaryWriter.Write(item.Value);
				binaryWriter.Write(item.Upgrade);
				binaryWriter.Write(item.Extension);
			}
		}
		return memoryStream.ToArray();
	}
}
