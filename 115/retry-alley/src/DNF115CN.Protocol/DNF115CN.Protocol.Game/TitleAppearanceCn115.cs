using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

/// <summary>Fixed-client C560/S560: an independent title appearance item, not worn attributes.</summary>
public static class TitleAppearanceCn115
{
	public const byte Category = 1;
	public const ushort OpCode = 560;
	public const ushort UnsupportedSelectedTitle = 5;
	public const ushort MissingItemOrSlot = 13;

	public static uint Parse(ReadOnlySpan<byte> body)
	{
		// Opcode560 uses the existing eight-byte XTEA block. The cipher leaves its
		// zero padding in the opened body; it is not another request field.
		if (body.Length != 4 && (body.Length != 8 || body.Slice(4).IndexOfAnyExcept((byte)0) >= 0))
		{
			throw new InvalidDataException("C560 requires one u32 itemId and only standard zero block padding");
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(body);
	}

	public static byte[] Success(uint itemId)
	{
		byte[] body = new byte[5];
		body[0] = 1;
		BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1), itemId);
		return body;
	}

	public static byte[] Failure(ushort error)
	{
		if (error is not (UnsupportedSelectedTitle or MissingItemOrSlot))
		{
			throw new ArgumentOutOfRangeException(nameof(error), "No C560 mapping is established for this failure");
		}
		byte[] body = new byte[3];
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error);
		return body;
	}

	/// <summary>Mode0's first field after its complete equipment array; other tail bytes are preserved.</summary>
	public static byte[] Project(ReadOnlySpan<byte> entityTail, uint itemId)
	{
		if (entityTail.Length < 4)
		{
			throw new InvalidDataException("Missing mode0 title appearance field");
		}
		byte[] copy = entityTail.ToArray();
		BinaryPrimitives.WriteUInt32LittleEndian(copy, itemId);
		return copy;
	}
}
