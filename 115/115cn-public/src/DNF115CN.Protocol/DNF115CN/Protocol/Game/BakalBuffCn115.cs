using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class BakalBuffCn115
{
	public sealed record Inventory(byte[] Counts, int LastUsed = 25, int Party = 0);

	public const ushort Stock = 2288;

	public const ushort Use = 2072;

	public static int ParseUse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid current Bakal skill request size");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(1));
		if ((num < 0 || num >= 5) ? true : false)
		{
			throw new InvalidDataException("Unknown Bakal raid skill");
		}
		return num;
	}

	public static byte[] EncodeStock(Inventory stock)
	{
		bool flag = stock.Counts.Length != 5;
		if (!flag)
		{
			int lastUsed = stock.LastUsed;
			bool flag2 = ((lastUsed < 0 || lastUsed > 25) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag;
		if (!flag3)
		{
			int lastUsed = stock.Party;
			bool flag2 = ((lastUsed < 0 || lastUsed > 3) ? true : false);
			flag3 = flag2;
		}
		if (flag3)
		{
			throw new ArgumentException("Invalid current Bakal buff inventory");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		binaryWriter.Write(stock.Counts);
		binaryWriter.Write(stock.LastUsed);
		binaryWriter.Write(stock.Party);
		return memoryStream.ToArray();
	}
}
