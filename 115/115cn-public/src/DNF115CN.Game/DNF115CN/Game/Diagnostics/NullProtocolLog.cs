using System;

namespace DNF115CN.Game.Diagnostics;

public sealed class NullProtocolLog : IProtocolLog
{
	public static readonly NullProtocolLog Instance = new NullProtocolLog();

	public void Write(ProtocolLogLevel level, string tag, string message, long? connectionId = null)
	{
	}

	public void Dump(long connectionId, string direction, string protocol, string description, ReadOnlySpan<byte> data)
	{
	}
}
