using System;
using System.IO;

namespace DNF115CN.Game.Protocol;

public static class Cn110ParadoxSelectorR1789
{
	public static byte ForDurableRegion(int region)
	{
		if ((region < 0 || region >= 255) ? true : false)
		{
			throw new InvalidDataException("Paradox region is outside native selector range");
		}
		return checked((byte)(region + 1));
	}

	public static byte ForRefresh(ReadOnlySpan<byte> request, int durableRegion)
	{
		byte b = ForDurableRegion(durableRegion);
		if (request.IsEmpty)
		{
			return b;
		}
		if (request.Length >= 2 && request[1] == b)
		{
			return request[1];
		}
		if (request[0] != b)
		{
			return b;
		}
		return request[0];
	}
}
