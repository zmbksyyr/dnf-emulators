using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class CharacterNameCn115
{
	public sealed record CreateRequest(byte Job, byte[] Name, byte Growth, byte[] Options)
	{
		public bool Odyssey => Options[8] == 2;
	}

	public static CreateRequest ParseCreate(ReadOnlySpan<byte> padded)
	{
		if (padded.Length < 16 || padded.Length % 8 != 0)
		{
			throw new InvalidDataException("Invalid create block length");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(padded.Slice(1));
		bool flag = ((num < 1 || num > 12) ? true : false);
		if (flag || 5 + num + 7 > padded.Length)
		{
			throw new InvalidDataException("Invalid create name length");
		}
		ReadOnlySpan<byte> span = padded.Slice(5, (int)num);
		if (span.Contains((byte)0))
		{
			throw new InvalidDataException("Embedded NUL in name");
		}
		ReadOnlySpan<byte> readOnlySpan = padded.Slice((int)(5 + num));
		byte[] array = new byte[10];
		readOnlySpan.Slice(0, Math.Min(readOnlySpan.Length, array.Length)).CopyTo(array);
		flag = array[4] != byte.MaxValue || array[6] > 15;
		if (!flag)
		{
			byte b = array[8];
			bool flag2 = ((b == 0 || b == 2) ? true : false);
			flag = !flag2;
		}
		if (flag || (readOnlySpan.Length > 10 && readOnlySpan.Slice(10).IndexOfAnyExcept((byte)0) >= 0))
		{
			throw new InvalidDataException("Unsupported creation selector layout");
		}
		return new CreateRequest(padded[0], span.ToArray(), array[6], array);
	}

	public static byte[] ParseCheck(ReadOnlySpan<byte> padded)
	{
		if (padded.Length < 16 || padded.Length % 16 != 0)
		{
			throw new InvalidDataException("Expected slot12-aligned name request");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(padded);
		bool flag = ((num < 1 || num > 12) ? true : false);
		if (flag || 4 + num > padded.Length)
		{
			throw new InvalidDataException("Name exceeds the current client UI limit");
		}
		int num2 = (int)(4 + num);
		if (padded.Length - num2 > 15 || padded.Slice(num2).IndexOfAnyExcept((byte)0) >= 0 || padded.Slice(4, (int)num).Contains((byte)0))
		{
			throw new InvalidDataException("Unexpected name request tail");
		}
		return padded.Slice(4, (int)num).ToArray();
	}
}
