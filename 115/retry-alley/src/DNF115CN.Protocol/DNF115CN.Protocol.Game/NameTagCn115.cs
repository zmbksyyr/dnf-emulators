using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class NameTagCn115
{
	public const short EquipmentSlot = 30;

	public const int EntityOffset = 9;

	public static byte[] Stats(uint item, uint expiry)
	{
		byte[] array = new byte[25];
		BinaryPrimitives.WriteUInt32LittleEndian(array, item);
		// 客户端把 Middle 读成 u32 item + u8 count + count*u32 + u64：
		// offset 4 是条目计数，不是到期时间；把 expiry 写进 offset 4 会被当成 count
		// （0xD0CC=204 条）导致越界读崩。这里 count 固定 0，到期时间放 u64 位。
		array[4] = 0;
		BinaryPrimitives.WriteUInt64LittleEndian(array.AsSpan(5), expiry);
		return array;
	}

	public static byte[] Entity(ReadOnlySpan<byte> tail, uint item, uint expiry)
	{
		CreatureWorldCn115.Read(tail);
		if (tail[8] != 0)
		{
			throw new InvalidDataException("Unsupported variable entity modifiers");
		}
		byte[] array = tail.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(9), item);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), expiry);
		return array;
	}
}
