using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class DisjointCn115
{
	public sealed record Request(byte Space, short Tool, uint Npc, ushort[] Slots);

	public sealed record Reward(ushort Slot, uint Item, uint Count);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 16 || body.Length % 16 != 0)
		{
			throw new InvalidDataException("Invalid disjoint length");
		}
		byte b = body[7];
		int num = 8 + b * 2;
		if (b == 0 || num > body.Length || body.Slice(num).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid disjoint count or suffix");
		}
		ushort[] array = new ushort[b];
		for (int i = 0; i < b; i++)
		{
			array[i] = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8 + i * 2));
		}
		if (array.Distinct().Count() != b)
		{
			throw new InvalidDataException("Duplicate disjoint source slot");
		}
		return new Request(body[0], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)), array);
	}

	public static byte[] Success(IReadOnlyList<ushort> sources, IReadOnlyList<Reward> rewards, uint gold, byte sourceSpace = 0)
	{
		int count = sources.Count;
		bool flag = ((count > 255 || count == 0) ? true : false);
		bool flag2 = flag;
		if (!flag2)
		{
			int count2 = rewards.Count;
			bool flag3 = ((count2 > 255 || count2 == 0) ? true : false);
			flag2 = flag3;
		}
		if (flag2)
		{
			throw new ArgumentException("Invalid disjoint result count");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write((byte)1);
		binaryWriter.Write((byte)sources.Count);
		foreach (ushort source in sources)
		{
			binaryWriter.Write(source);
		}
		binaryWriter.Write(sourceSpace);
		binaryWriter.Write((ushort)0);
		binaryWriter.Write((byte)rewards.Count);
		foreach (Reward reward in rewards)
		{
			binaryWriter.Write(reward.Slot);
			binaryWriter.Write(reward.Item);
			binaryWriter.Write(reward.Count);
		}
		binaryWriter.Write(gold);
		binaryWriter.Write(0u);
		binaryWriter.Write(new byte[5]);
		while (memoryStream.Length % 16 != 0L)
		{
			binaryWriter.Write((byte)0);
		}
		return memoryStream.ToArray();
	}

	public static byte[] Failure()
	{
		return new byte[16]
		{
			0, 19, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
	}
}
