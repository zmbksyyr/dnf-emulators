using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

/// <summary>
/// CN115 mode0 (TownSlayerEntityCn115) 实体尾部的迷雾誓约/赛季等级字段读写辅助。
/// 官方 1.1.0 抓包与原生逻辑证实：位于 124 字节 StarEmblemCn115 块之前紧邻的 4 字节（tail.Length - 128）。
/// 该偏移相对尾部固定，不受可变长度宠物名的影响。
/// </summary>
public static class SeasonLevelCn115
{
	public const int TailOffsetFromEnd = StarEmblemCn115.StateSize + 4;

	public static byte[] ApplyEntityTail(ReadOnlySpan<byte> entityTail, uint level)
	{
		if (entityTail.Length < TailOffsetFromEnd)
		{
			throw new ArgumentException("Missing entity season level field", nameof(entityTail));
		}
		byte[] array = entityTail.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(array.Length - TailOffsetFromEnd, 4), level);
		return array;
	}

	public static uint ReadEntityTail(ReadOnlySpan<byte> entityTail)
	{
		if (entityTail.Length < TailOffsetFromEnd)
		{
			throw new ArgumentException("Missing entity season level field", nameof(entityTail));
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(entityTail.Slice(entityTail.Length - TailOffsetFromEnd, 4));
	}
}
