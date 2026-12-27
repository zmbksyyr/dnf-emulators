using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class EquipmentUpgradeCn115
{
	public sealed record Request(byte Space, short Slot, uint Mode);

	public const ushort OpCode = 2135;

	public const ushort GenericError = 19;

	public const ushort MaterialError = 17;

	public static Request Parse(ReadOnlySpan<byte> plain)
	{
		if (plain.Length != 8)
		{
			throw new InvalidDataException("C2135 requires an eight-byte body");
		}
		Request request = new Request(plain[1], BinaryPrimitives.ReadInt16LittleEndian(plain.Slice(2)), BinaryPrimitives.ReadUInt32LittleEndian(plain.Slice(4)));
		byte space = request.Space;
		bool flag = ((space == 0 || space == 3) ? true : false);
		bool flag2 = !flag || request.Slot < 0;
		if (!flag2)
		{
			uint mode = request.Mode;
			bool flag3 = mode - 1 <= 1;
			flag2 = !flag3;
		}
		if (flag2)
		{
			throw new InvalidDataException("Unsupported C2135 target or mode");
		}
		return request;
	}

	public static byte[] Identity(Request request)
	{
		byte[] array = new byte[8] { 0, request.Space, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(2), request.Slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), request.Mode);
		return array;
	}

	public static byte[] Success(short slot, uint item)
	{
		byte[] array = new byte[7] { 1, 0, 0, 0, 0, 0, 0 };
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(1), slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), item);
		return array;
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[3];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
