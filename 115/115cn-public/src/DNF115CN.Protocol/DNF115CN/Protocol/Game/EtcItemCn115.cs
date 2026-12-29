using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class EtcItemCn115
{
	public sealed record Request(short SourceSlot, byte SourceSpace, uint Action, uint TargetSpace, short TargetSlot);

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 80 || body.Slice(3, 4).IndexOfAnyExcept((byte)0) >= 0 || body.Slice(19, 44).IndexOfAnyExcept((byte)0) >= 0 || BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(63)) != 1 || body.Slice(67).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Unsupported etc-item request extent or multi-target operation");
		}
		return checked(new Request((short)BinaryPrimitives.ReadUInt16LittleEndian(body), body[2], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(7)), BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(11)), (short)BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(15))));
	}

	public static byte[] Result(Request r, ushort error = 0, uint consumed = 1u)
	{
		byte[] array = new byte[16];
		int num = 1;
		array[0] = ((error == 0) ? ((byte)1) : ((byte)0));
		if (error != 0)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(num), error);
			num += 2;
		}
		BinaryPrimitives.WriteInt16LittleEndian(array.AsSpan(num), r.SourceSlot);
		num += 2;
		array[num++] = r.SourceSpace;
		BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), r.Action);
		num += 4;
		if (error == 0)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(array.AsSpan(num), consumed);
		}
		return array;
	}
}
