using System;

namespace DNF115CN.Protocol.Framing;

public sealed class FrameDecodeException(string message, byte[] raw) : Exception(message)
{
	public byte[] Raw { get; } = raw;
}
