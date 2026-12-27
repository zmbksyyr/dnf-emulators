using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class MoveMapCn115
{
	public const int SemanticLength = 123;

	public const int AlignedLength = 128;

	public const int PlacementOffset = 100;

	public const int PlacementLength = 18;

	public static byte[] Failure(ushort error = 0)
	{
		byte[] body = new byte[8];
		BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(1), error);
		return body;
	}

	public static byte[] Placement(ReadOnlySpan<byte> request)
	{
		if (request.Length != 128)
		{
			throw new InvalidDataException("Invalid CN map-move request length");
		}
		return request.Slice(100, 18).ToArray();
	}

	public static void WritePlacement(Span<byte> mapPrefix, ReadOnlySpan<byte> placement)
	{
		if (mapPrefix.Length != 32 || placement.Length != 18)
		{
			throw new InvalidDataException("Invalid CN map placement");
		}
		placement.CopyTo(mapPrefix.Slice(13));
	}
}
