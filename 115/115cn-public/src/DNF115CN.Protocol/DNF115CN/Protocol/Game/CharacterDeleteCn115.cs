using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CharacterDeleteCn115
{
	public sealed record Request(ushort Slot, byte[] Name);

	public static Request Parse(ReadOnlySpan<byte> padded)
	{
		if (padded.Length < 8 || padded.Length % 8 != 0)
		{
			throw new InvalidDataException("Invalid deletion block length");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(padded.Slice(2));
		bool flag = ((num < 1 || num > 12) ? true : false);
		if (flag || 6 + num > padded.Length)
		{
			throw new InvalidDataException("Invalid deletion name length");
		}
		int num2 = (int)(6 + num);
		if (padded.Length - num2 > 7 || padded.Slice(num2).IndexOfAnyExcept((byte)0) >= 0 || padded.Slice(6, (int)num).Contains((byte)0))
		{
			throw new InvalidDataException("Invalid deletion padding or name");
		}
		return new Request(BinaryPrimitives.ReadUInt16LittleEndian(padded), padded.Slice(6, (int)num).ToArray());
	}

	public static byte[] Reply(ushort slot, bool success)
	{
		byte[] array = new byte[8]
		{
			success ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0,
			0,
			0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan((!success) ? 1 : 2), (ushort)(success ? slot : 2));
		return array;
	}
}
