using System;

namespace DNF115CN.Protocol.Game;

public static class DungeonGateCn115
{
	public const ushort Notification = 312;

	public static byte[] Complete(ReadOnlySpan<byte> opaque)
	{
		if (opaque.Length != 5)
		{
			throw new ArgumentException("Gate completion requires five opaque bytes", "opaque");
		}
		return opaque.ToArray();
	}
}
