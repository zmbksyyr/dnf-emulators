using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class ForgingCn115
{
	public sealed record Request(byte Space, short Slot, uint Item, short MaterialSlot, byte Mode, byte MaterialSpace);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length < 16 || body.Length % 4 != 0)
		{
			throw new InvalidDataException("Truncated forging request");
		}
		int num = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9));
		if (num < 0 || num > 4096 || ((15 + num + 3) & -4) != body.Length || body.Slice(15 + num).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid forging name extent");
		}
		return new Request(body[0], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(1)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(3)), BinaryPrimitives.ReadInt16LittleEndian(body.Slice(7)), body[13 + num], body[14 + num]);
	}

	public static byte[] Success(Request r, uint remaining, byte before, byte after, bool won)
	{
		byte[] obj = new byte[16]
		{
			1, 0, 0, 0, 0, 0, 0, 0, 0, 0,
			0, 0, 0, 0, 0, 0
		};
		BinaryPrimitives.WriteInt16LittleEndian(obj.AsSpan(1), r.MaterialSlot);
		BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(3), remaining);
		obj[7] = before;
		obj[8] = ((!won) ? ((byte)1) : ((byte)0));
		obj[9] = after;
		obj[10] = r.Space;
		BinaryPrimitives.WriteInt16LittleEndian(obj.AsSpan(11), r.Slot);
		return obj;
	}

	public static byte[] Failure(ushort code)
	{
		byte[] array = new byte[4];
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), code);
		return array;
	}
}
