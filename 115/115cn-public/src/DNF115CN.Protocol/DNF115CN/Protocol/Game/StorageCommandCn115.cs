using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class StorageCommandCn115
{
	public sealed record SortRequest(byte Space, byte Category, short[] Destinations);

	public static SortRequest Sort(ReadOnlySpan<byte> body)
	{
		if (body.Length < 8 || body.Length % 8 != 0)
		{
			throw new InvalidDataException("Truncated C20");
		}
		int num = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2));
		int num2 = checked(4 + num * 2);
		if (num > 32767 || num2 > body.Length || body.Length - num2 > 11)
		{
			throw new InvalidDataException("Invalid C20");
		}
		short[] array = new short[num];
		for (int i = 0; i < num; i++)
		{
			array[i] = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(4 + i * 2));
		}
		return new SortRequest(body[0], body[1], array);
	}

	public static byte[] SortSuccess(byte space)
	{
		return SortReply(space, null);
	}

	public static byte[] SortFailure(byte space, ushort error = 19)
	{
		return SortReply(space, error);
	}

	private static byte[] SortReply(byte space, ushort? error)
	{
		if (space > 127 || error > 127)
		{
			throw new ArgumentOutOfRangeException("space");
		}
		byte[] array = new byte[16];
		int num = 0;
		array[num++] = ((!error.HasValue) ? ((byte)1) : ((byte)0));
		if (error.HasValue)
		{
			ushort valueOrDefault = error.GetValueOrDefault();
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), valueOrDefault);
			num += 2;
		}
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), 4u);
		num += 4;
		array[num++] = 8;
		array[num++] = space;
		array[num++] = 16;
		array[num] = (byte)error.GetValueOrDefault();
		return array;
	}

	public static uint GoldAmount(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length != 8 && length != 16) || 1 == 0)
		{
			throw new InvalidDataException("Invalid gold request block length");
		}
		uint num = BinaryPrimitives.ReadUInt32LittleEndian(body);
		if (num == 0)
		{
			throw new InvalidDataException("Gold transfer must be positive");
		}
		return num;
	}

	public static byte[] GoldSuccess(uint amount)
	{
		byte[] array = new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(1), amount);
		return array;
	}

	public static byte[] UpgradeSuccess(ushort op)
	{
		if ((uint)(op - 305) > 1u)
		{
			throw new ArgumentOutOfRangeException("op");
		}
		byte[] array = new byte[(op == 305) ? 8 : 16];
		array[0] = 1;
		return array;
	}
}
