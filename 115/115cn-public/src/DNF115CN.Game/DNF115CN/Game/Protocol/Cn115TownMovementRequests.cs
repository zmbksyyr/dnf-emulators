using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

public static class Cn115TownMovementRequests
{
	public const int SetUserAreaLength = 25;

	public const int SetUserAreaTrailerLength = 12;

	public static bool TryParseSetUserArea(ReadOnlySpan<byte> plaintext, out Cn115TownAreaRequest request)
	{
		request = default;
		if (plaintext.Length < SetUserAreaLength)
		{
			return false;
		}
		request = new Cn115TownAreaRequest(BinaryPrimitives.ReadUInt32LittleEndian(plaintext), BinaryPrimitives.ReadUInt32LittleEndian(plaintext.Slice(4)), BinaryPrimitives.ReadUInt16LittleEndian(plaintext.Slice(8)), BinaryPrimitives.ReadUInt16LittleEndian(plaintext.Slice(10)), plaintext[12], plaintext.Slice(13, SetUserAreaTrailerLength).ToArray());
		return true;
	}

	// 官方 C2S 36 被门禁拒绝时回 S2C cat=1 op=36：00 13 00 + u32 town + u32 area + 补零（16 字节）。
	public static byte[] BuildSetUserAreaRejected(uint town, uint area)
	{
		byte[] array = new byte[16];
		array[1] = 19;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), town);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7), area);
		return array;
	}
}
