using System;

namespace DNF115CN.Protocol.Game;

public static class PastQuestsCn115
{
	public const ushort PrepareOpCode = 1422;

	public const ushort CompleteOpCode = 2279;

	public static bool IsPrepareRequest(ReadOnlySpan<byte> body)
	{
		if (body.Length is 4 or 8)
		{
			return body.IndexOfAnyExcept((byte)0) < 0;
		}
		return false;
	}

	public static bool IsCompleteRequest(ReadOnlySpan<byte> body)
	{
		int length = body.Length;
		if ((length == 0 || length == 8) ? true : false)
		{
			return body.IndexOfAnyExcept((byte)0) < 0;
		}
		return false;
	}

	public static byte[] Success()
	{
		return new byte[8] { 1, 0, 0, 0, 0, 0, 0, 0 };
	}
}
