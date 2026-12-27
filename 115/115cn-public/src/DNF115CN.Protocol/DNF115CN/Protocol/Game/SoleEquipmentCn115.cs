using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class SoleEquipmentCn115
{
	public sealed record QualityRequest(byte Opaque, byte Space, short Slot, int MaterialGroup, short TicketSlot);

	public sealed record CreateRequest(byte Opaque, uint Item, int MaterialGroup);

	public const ushort QualityOpCode = 2289;

	public const ushort CreateOpCode = 2290;

	public const int QualityOffset = 203;

	public static QualityRequest ParseQuality(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid sole quality request length");
		}
		return new QualityRequest(body[0], body[1], BinaryPrimitives.ReadInt16LittleEndian(body.Slice(2)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)), BinaryPrimitives.ReadInt16LittleEndian(body.Slice(8)));
	}

	public static CreateRequest ParseCreate(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid sole creation request length");
		}
		return new CreateRequest(body[0], BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1)), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)));
	}

	public static byte Quality(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Invalid sole equipment instance");
		}
		return core[203];
	}

	public static byte[] WithQuality(ReadOnlySpan<byte> core, byte quality)
	{
		Quality(core);
		byte[] array = core.ToArray();
		array[203] = quality;
		return array;
	}

	public static byte[] Result(bool success, ushort error = 0)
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
		if (!success)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		}
		return array;
	}
}
