using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class LimitCubeCn115
{
	public const ushort OpCode = 338;

	public const ushort FailureGeneric = 1;

	public const ushort FailureInventoryFull = 22;

	public sealed record Request(ushort InputSlot, uint InputItemId, ushort CubeSlot, byte SelectedOptionIndex);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 9 || (body.Length != 9 && body.Length != 16))
		{
			throw new InvalidDataException("C338 limited-cube request requires 9 bytes (or 16-byte padded block)");
		}
		ushort inputSlot = BinaryPrimitives.ReadUInt16LittleEndian(body);
		uint inputItemId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2));
		ushort cubeSlot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6));
		byte selectedOptionIndex = body[8];
		if (inputSlot > short.MaxValue || cubeSlot > short.MaxValue || inputItemId == 0 || inputItemId > int.MaxValue)
		{
			throw new InvalidDataException("Invalid C338 limited-cube slot or item");
		}
		return new Request(inputSlot, inputItemId, cubeSlot, selectedOptionIndex);
	}

	public static byte[] Success(
		uint resultItemId,
		ushort resultSlot,
		int resultCount,
		bool isJackpot = false,
		uint bonusItemId = 0,
		ushort bonusSlot = 0,
		int bonusCount = 0,
		byte resultType = 0)
	{
		if (resultItemId == 0 || resultItemId > int.MaxValue || resultCount <= 0)
		{
			throw new ArgumentException("Invalid limited-cube reward");
		}
		if (bonusItemId == 0 ? (bonusSlot != 0 || bonusCount != 0) : (bonusItemId > int.MaxValue || bonusCount <= 0))
		{
			throw new ArgumentException("Invalid limited-cube bonus reward");
		}
		byte[] array = new byte[32];
		array[0] = 1;
		array[1] = resultType;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(2), resultItemId);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(6), resultSlot);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(8), resultCount);
		array[12] = isJackpot ? (byte)1 : (byte)0;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(13), bonusItemId);
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(17), bonusSlot);
		BinaryPrimitives.WriteInt32LittleEndian(array.AsSpan(19), bonusCount);
		return array;
	}

	public static byte[] Failure(ushort error = FailureGeneric)
	{
		byte[] array = new byte[16];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		return array;
	}
}
