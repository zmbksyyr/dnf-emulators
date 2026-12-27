using System;
using System.Buffers.Binary;

namespace DNF115CN.Game.Protocol;

public static class Cn115TownMovementRequests
{
	public const int SetUserAreaLength = 25;

	public const int SetUserAreaTrailerLength = 12;

	public static bool TryParseSetUserArea(ReadOnlySpan<byte> plaintext, out Cn115TownAreaRequest request)
	{
		request = default;
		if (plaintext.Length < SetUserAreaLength)
		{
			return false;
		}
		request = new Cn115TownAreaRequest(BinaryPrimitives.ReadUInt32LittleEndian(plaintext), BinaryPrimitives.ReadUInt32LittleEndian(plaintext.Slice(4)), BinaryPrimitives.ReadUInt16LittleEndian(plaintext.Slice(8)), BinaryPrimitives.ReadUInt16LittleEndian(plaintext.Slice(10)), plaintext[12], plaintext.Slice(13, SetUserAreaTrailerLength).ToArray());
		return true;
	}
}
