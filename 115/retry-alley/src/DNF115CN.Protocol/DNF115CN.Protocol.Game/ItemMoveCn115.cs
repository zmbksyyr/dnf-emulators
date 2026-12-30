using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class ItemMoveCn115
{
	public sealed record Request(byte Bag, short Slot, uint Item, uint Count, byte OtherBag, short OtherSlot, uint OtherItem, byte AppearanceFlag);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		return Parse(body, allowEmpty: false);
	}

	public static Request Parse(ReadOnlySpan<byte> body, bool allowEmpty)
	{
		if (body.Length != 32 || body.Slice(18, 4).IndexOfAnyExcept((byte)0) >= 0 || BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(22)) != uint.MaxValue || body.Slice(26, 2).IndexOfAnyExcept((byte)0) >= 0 || body[28] > 1 || body.Slice(29).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported CN115 move extension");
		}
		Request request = new Request(body[0], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7)), body[11], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(12)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(14)), body[28]);
		if (request.Slot < 0 || request.OtherSlot < 0 || (!allowEmpty && request.Item == 0 && request.OtherItem == 0))
		{
			throw new InvalidDataException("Expected a nonempty item move");
		}
		return request;
	}

	public static byte[] BuildRequest(Request value)
	{
		byte[] array = new byte[32];
		array[0] = value.Bag;
		array[11] = value.OtherBag;
		array[28] = value.AppearanceFlag;
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(1), value.Slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(3), value.Item);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(7), value.Count);
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(12), value.OtherSlot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(14), value.OtherItem);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(22), uint.MaxValue);
		Parse(array, allowEmpty: true);
		return array;
	}

	public static byte[] BuildSuccess(Request value, ReadOnlySpan<byte> trailer)
	{
		if (trailer.Length != 5)
		{
			throw new ArgumentException("Expected opaque five-byte trailer");
		}
		BuildRequest(value);
		byte[] array = new byte[24]
		{
			1, value.Bag, 0, 0, 0, 0, 0, 0, value.OtherBag, 0,
			0, 0, 0, 0, 0, value.AppearanceFlag, 0, 0, 0, 0,
			0, 0, 0, 0
		};
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(2), value.Slot);
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(4), value.Count);
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(9), value.OtherSlot);
		trailer.CopyTo(array.AsSpan(16));
		return array;
	}
}
