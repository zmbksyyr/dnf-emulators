using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class RandomBoxCn115
{
	public sealed record Request(ushort Mode, ushort Slot, uint Context);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 8)
		{
			throw new InvalidDataException("C27 requires an eight-byte body");
		}
		ushort num = BinaryPrimitives.ReadUInt16LittleEndian(body);
		if (num > 1)
		{
			throw new InvalidDataException("Unknown random-box mode");
		}
		return new Request(num, BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(4)));
	}

	public static byte[] Success(ushort sourceSlot, byte[] rewardCore, uint quantity, bool avatar = false)
	{
		if (rewardCore.Length != 212 || quantity == 0)
		{
			throw new ArgumentException("Invalid random-box reward");
		}
		byte[] array = new byte[avatar ? 228 : 224];
		array[0] = 1;
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), sourceSlot);
		rewardCore.CopyTo(array, 3);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(avatar ? 219 : 215), quantity);
		return array;
	}

	public static byte[] Failure(ushort error)
	{
		byte[] array = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
