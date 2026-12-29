using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class NpcBuyCn115
{
	public sealed record Request(uint Item, uint Value, uint Shop, uint Npc, byte Mode, uint Row = 0u);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		bool flag = body.Length != 24 || body.Slice(21).IndexOfAnyExcept((byte)0) >= 0;
		if (!flag)
		{
			byte b = body[16];
			bool flag2 = ((b == 7 || b == 18) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			throw new InvalidDataException("Unsupported NPC purchase layout");
		}
		Request request = new Request(BinaryPrimitives.ReadUInt32LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(12)), body[16], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(17)));
		if (request.Item == 0 || request.Value == 0 || request.Shop == 0 || request.Npc == 0)
		{
			throw new InvalidDataException("Empty purchase");
		}
		return request;
	}

	public static byte[] Success(uint gold, ReadOnlySpan<byte> item, uint npc = 0u, uint purchasedItem = 0u)
	{
		if (item.Length != 212)
		{
			throw new ArgumentException("Expected inventory row");
		}
		byte[] array = new byte[240];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), gold);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), npc);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(17), purchasedItem);
		item.CopyTo(array.AsSpan(21));
		return array;
	}
}
