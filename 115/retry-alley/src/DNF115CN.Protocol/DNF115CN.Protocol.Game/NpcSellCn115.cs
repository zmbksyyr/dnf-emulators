using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class NpcSellCn115
{
	public sealed record Row(byte Space, ushort Slot, uint Count, uint Context = 0u);

	public sealed record Request(uint Npc, uint Shop, Row[] Rows);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		// 客户端 ItemSellConfirmWindow / ItemWarningActionConfirmWindow 发的 20B 单行体
		// 是 [u32 npc][u32 shop][u8 count=1][u8 space][u16 slot][u32 count][u32 context]，
		// 正好是 9B 头 + 1B 行数 + 11B 行 = 20B；旧实现强制补齐到 8B 边界并要求尾部 0，
		// 把这个合法体判成 Invalid sale trailer，导致 opcode 22 在真实客户端永远无处理。
		// 现在允许“精确载荷长度”或“8B 补齐长度”，尾部只能是 0。
		if (body.Length < 20 || body[8] == 0)
		{
			throw new InvalidDataException("Invalid sale header");
		}
		int payloadLength = 9 + body[8] * 11;
		int paddedLength = (payloadLength + 7) / 8 * 8;
		if (body.Length < payloadLength || body.Length > paddedLength || body.Slice(payloadLength).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid sale trailer");
		}
		Row[] array = new Row[body[8]];
		HashSet<(byte, ushort)> hashSet = new HashSet<(byte, ushort)>();
		for (int i = 0; i < array.Length; i++)
		{
			int num3 = 9 + i * 11;
			Row row = new Row(body[num3], BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(num3 + 1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num3 + 3)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(num3 + 7)));
			if (row.Count == 0 || row.Slot > 32767 || !hashSet.Add((row.Space, row.Slot)))
			{
				throw new InvalidDataException("Invalid or duplicate sale slot");
			}
			array[i] = row;
		}
		return new Request(BinaryPrimitives.ReadUInt32LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)), array);
	}

	public static byte[] Success(uint gold, IReadOnlyList<Row> remaining)
	{
		int count = remaining.Count;
		if ((count > 255 || count == 0) ? true : false)
		{
			throw new ArgumentOutOfRangeException("remaining");
		}
		byte[] array = new byte[(9 + remaining.Count * 7 + 7) / 8 * 8];
		array[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), gold);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(5), (uint)remaining.Count);
		for (int i = 0; i < remaining.Count; i++)
		{
			int num = 9 + i * 7;
			array[num] = remaining[i].Space;
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num + 1), remaining[i].Slot);
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num + 3), remaining[i].Count);
		}
		return array;
	}
}
