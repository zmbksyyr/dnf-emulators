using System;
using System.Buffers.Binary;
using System.IO;

namespace DNF115CN.Protocol.Game;

public static class BoostUpCapsuleCn115
{
	public const ushort ClaimCommand = 2300;

	public static uint ParseClaim(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if (length < 5 || length > 64)
		{
			throw new InvalidDataException($"Unsupported C2300 body length {body.Length}");
		}
		return BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(1));
	}

	public static byte[] BuildReply(bool granted)
	{
		return new byte[16]
		{
			granted ? ((byte)1) : ((byte)0),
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
	}
}
