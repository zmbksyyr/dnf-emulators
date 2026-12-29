using System;

namespace DNF115CN.Game.Diagnostics;

public interface IProtocolLog
{
	void Write(ProtocolLogLevel level, string tag, string message, long? connectionId = null);

	void Dump(long connectionId, string direction, string protocol, string description, ReadOnlySpan<byte> data);
}
