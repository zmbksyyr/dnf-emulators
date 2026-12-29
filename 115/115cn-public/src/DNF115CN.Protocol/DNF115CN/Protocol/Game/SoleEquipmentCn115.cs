using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class SoleEquipmentCn115
{
	public sealed record QualityRequest(byte Opaque, byte Space, short Slot, int MaterialGroup, short TicketSlot);

	public sealed record CreateRequest(byte Opaque, uint Item, int MaterialGroup);

	public sealed record OptionRequest(byte Action, byte Space, short Slot, uint Item, ushort Option);

	public const ushort QualityOpCode = 2289;

	public const ushort CreateOpCode = 2290;

	public const ushort OptionOpCode = 2475;

	public const int QualityOffset = 203;

	public const int OptionOffset = 154;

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

	public static OptionRequest ParseOption(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16)
		{
			throw new InvalidDataException("Invalid sole option request length");
		}
		byte action = body[0];
		byte space = body[1];
		short slot = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(2));
		uint item = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(6));
		ushort option = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(10));
		if (action != 0 || (space != 0 && space != 3) || slot < 0 || item == 0 || option == 0)
		{
			throw new InvalidDataException($"Invalid sole option request action={action} address=({space},{slot}) item={item} option={option}");
		}
		return new OptionRequest(action, space, slot, item, option);
	}

	public static ushort Option(ReadOnlySpan<byte> core)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Invalid sole equipment instance");
		}
		return BinaryPrimitives.ReadUInt16LittleEndian(core.Slice(OptionOffset));
	}

	public static byte[] WithOption(ReadOnlySpan<byte> core, ushort option)
	{
		if (core.Length != 212)
		{
			throw new InvalidDataException("Invalid sole equipment instance");
		}
		byte[] array = core.ToArray();
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(OptionOffset), option);
		return array;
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
