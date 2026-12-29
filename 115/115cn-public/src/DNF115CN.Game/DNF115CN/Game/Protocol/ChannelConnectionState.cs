using System.Collections.Generic;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

public sealed class ChannelConnectionState(long connectionId, IPacketSink sink, LogicalSession session)
{
	private ushort _sequence;

	public long ConnectionId { get; } = connectionId;

	public IPacketSink Sink { get; } = sink;

	public LogicalSession Session { get; } = session;

	public bool ScriptSent { get; set; }

	public List<string> Seen { get; } = new List<string>();

	public ushort NextSequence()
	{
		return _sequence++;
	}
}
