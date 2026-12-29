using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Protocol.Game;

public static class ExplorerClubCn115
{
	public const ushort Query = 1395;

	public const ushort State = 1331;

	public const ushort Purchase = 1406;

	public const int ShopBlobLength = 8304;

	public static ExplorerQueryCn115? ReadQuery(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 6 || length == 16) ? true : false);
		if (!flag || body.Slice(6).ContainsAnyExcept((byte)0))
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2));
		if (num > 2)
		{
			return null;
		}
		return new ExplorerQueryCn115(BinaryPrimitives.ReadUInt16LittleEndian(body), num);
	}

	public static ExplorerPurchaseCn115? ReadPurchase(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		bool flag = ((length == 9 || length == 16) ? true : false);
		if (!flag || body.Slice(9).ContainsAnyExcept((byte)0))
		{
			return null;
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
		uint num2 = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(5));
		if (body[0] > 4 || num == 0 || num > int.MaxValue || num2 == 0 || num2 > int.MaxValue)
		{
			return null;
		}
		return new ExplorerPurchaseCn115(body[0], num, num2);
	}

	public static byte[] Overview(ExplorerQueryCn115 request, byte server, uint channel, uint createdDate, ReadOnlySpan<byte> name, ExplorerOverviewCn115 state)
	{
		if (request.Mode > 1 || state.Level == 0 || name.Length > 16 || state.Purchases.Count > 1024 || state.Wallets.Keys.Any((byte s) => s > 4))
		{
			throw new ArgumentException("Invalid explorer overview");
		}
		byte[] array = new byte[8304];
		BinaryPrimitives.WriteUInt32LittleEndian(array, state.Level);
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(8), state.Experience);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(68), state.Characters);
		foreach (var (b2, tuple2) in state.Wallets)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(72 + 8 * b2), tuple2.Item1);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(76 + 8 * b2), tuple2.Item2);
		}
		int num = 112;
		foreach (var (value, value2) in state.Purchases.OrderBy((KeyValuePair<uint, uint> p) => p.Key))
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), value);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 4), value2);
			num += 8;
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		Identity(binaryWriter, request, server, channel);
		binaryWriter.Write(createdDate);
		binaryWriter.Write(new byte[4]);
		binaryWriter.Write(array.Length);
		binaryWriter.Write(array);
		binaryWriter.Write(name.Length);
		binaryWriter.Write(name);
		binaryWriter.Write((ushort)0);
		binaryWriter.Write(0u);
		binaryWriter.Write((ushort)0);
		binaryWriter.Write((byte)0);
		binaryWriter.Write(0u);
		binaryWriter.Write(0u);
		return memoryStream.ToArray();
	}

	public static byte[] Roster(ExplorerQueryCn115 request, byte server, uint channel, ReadOnlySpan<byte> roster)
	{
		if (request.Mode != 2 || roster.Length != 5500)
		{
			throw new ArgumentException("Invalid explorer roster");
		}
		using MemoryStream memoryStream = new MemoryStream();
		using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
		Identity(binaryWriter, request, server, channel);
		binaryWriter.Write(roster.Length);
		binaryWriter.Write(roster);
		binaryWriter.Write(0u);
		binaryWriter.Write(0u);
		binaryWriter.Write(0u);
		binaryWriter.Write((ushort)0);
		binaryWriter.Write(0f);
		return memoryStream.ToArray();
	}

	public static byte[] PurchaseReply(bool success, ushort error = 3)
	{
		if (success)
		{
			return new byte[1] { 1 };
		}
		return new byte[3]
		{
			0,
			(byte)error,
			(byte)(error >> 8)
		};
	}

	private static void Identity(BinaryWriter writer, ExplorerQueryCn115 query, byte server, uint channel)
	{
		writer.Write((byte)1);
		writer.Write(query.Mode);
		writer.Write(server);
		writer.Write(channel);
		writer.Write(query.Character);
	}
}
