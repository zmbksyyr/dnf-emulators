using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class SkinSlotCn115
{
	public sealed record Request(short SourceSlot, ushort Slot);

	public const ushort Command = 857;

	public const uint AuraAction = 101u;

	public const uint CreatureAction = 224u;

	public static bool Handles(uint action)
	{
		if (action == 101 || action == 224)
		{
			return true;
		}
		return false;
	}

	public static ushort Slot(uint action)
	{
		return action switch
		{
			101u => 11, 
			224u => 33, 
			_ => throw new InvalidDataException("Unsupported skin-slot action"), 
		};
	}

	public static byte Mask(ushort slot)
	{
		return slot switch
		{
			11 => 8, 
			33 => 32, 
			_ => throw new InvalidDataException("Unsupported skin-slot window"), 
		};
	}

	public static Request Parse(ReadOnlySpan<byte> body)
	{
		if (body.Length != 16 || body.Slice(4).IndexOfAnyExcept((byte)0) >= 0)
		{
			throw new InvalidDataException("Invalid C857 extent");
		}
		short num = BinaryPrimitives.ReadInt16LittleEndian(body);
		ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2));
		if (num < -1)
		{
			throw new InvalidDataException("Invalid C857 source slot");
		}
		Mask(slot);
		return new Request(num, slot);
	}

	public static byte[] Result(ushort slot, ushort error = 0)
	{
		Mask(slot);
		byte[] array = new byte[16]
		{
			(error == 0) ? ((byte)1) : ((byte)0),
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0,
			0
		};
		if (error != 0)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(1), error);
		}
		BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan((error == 0) ? 1 : 3), slot);
		return array;
	}
}
