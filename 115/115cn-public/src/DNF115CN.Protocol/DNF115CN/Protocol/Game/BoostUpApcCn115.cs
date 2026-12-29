using System;
using System.Buffers.Binary;

namespace DNF115CN.Protocol.Game;

public static class BoostUpApcCn115
{
	public const ushort RequestCommand = 2334;

	public const ushort TagCommand = 1811;

	public const ushort SelectionNotification = 1754;

	public const ushort OwnerNotification = 1382;

	public const ushort ActiveNotification = 1879;

	public const ushort Group = 3;

	public static bool IsRequest(ReadOnlySpan<byte> body)
	{
		if (body.Length == 4)
		{
			return BinaryPrimitives.ReadUInt32LittleEndian(body) == 1;
		}
		return false;
	}

	public static bool IsTagRequest(ReadOnlySpan<byte> body)
	{
		if (body.Length == 8 && BinaryPrimitives.ReadInt32LittleEndian(body) == 3)
		{
			return BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)) == 0;
		}
		return false;
	}

	public static byte[] Accepted()
	{
		return new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
	}

	public static byte[] Selection(uint specialIndex)
	{
		if (specialIndex == 0)
		{
			throw new ArgumentOutOfRangeException("specialIndex");
		}
		byte[] array = new byte[522];
		array[0] = 1;
		Span<byte> span = array.AsSpan(1, 519);
		BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(1), 3);
		span[4] = (span[5] = (span[6] = 1));
		BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(11), specialIndex);
		span.Slice(23, 16).Fill(byte.MaxValue);
		return array;
	}

	public static byte[] Owner(ushort uid)
	{
		if (uid == 0 || uid == ushort.MaxValue)
		{
			throw new ArgumentOutOfRangeException("uid");
		}
		byte[] array = new byte[12]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0
		};
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), uid);
		return array;
	}

	public static byte[] Active()
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt16LittleEndian(array, 3);
		return array;
	}
}
