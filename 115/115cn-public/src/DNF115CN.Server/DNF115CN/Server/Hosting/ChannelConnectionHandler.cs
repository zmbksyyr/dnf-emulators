using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Framing;
using DNF115CN.Server.Diagnostics;

namespace DNF115CN.Server.Hosting;

public sealed class ChannelConnectionHandler(ServerLog log, ChannelDispatcher dispatcher, LogicalSessionStore sessions, bool dumpRawReads, bool batchRepliesPerRead = false) : IConnectionHandler
{
	private sealed class ConnectionScope(ChannelConnectionState state, LogicalSession session)
	{
		public ChannelFrameSplitter Splitter { get; } = new ChannelFrameSplitter();

		public ChannelConnectionState State { get; } = state;

		public LogicalSession Session { get; } = session;
	}

	public ListenerRole Role => ListenerRole.Channel;

	public Task OnConnectedAsync(Connection connection, SocketFrameWriter writer, CancellationToken ct)
	{
		LogicalSession orCreate = sessions.Attach(LogicalSessionStore.KeyForRemote(connection.RemoteAddress));
		IPacketSink packetSink2;
		if (!batchRepliesPerRead)
		{
			IPacketSink packetSink = writer;
			packetSink2 = packetSink;
		}
		else
		{
			IPacketSink packetSink = new BatchPacketSink(writer, (ReadOnlyMemory<byte> bytes, string label) =>
			{
				log.Dump(connection.Id, "QUEUED", "channel", label, bytes.Span);
			});
			packetSink2 = packetSink;
		}
		IPacketSink sink = packetSink2;
		connection.State = new ConnectionScope(new ChannelConnectionState(connection.Id, sink, orCreate), orCreate);
		log.Write(LogLevel.Debug, "CHANNEL", "等待客户端首条报文（频道服由客户端先说话）", connection.Id);
		return Task.CompletedTask;
	}

	public async Task OnDataAsync(Connection connection, ReadOnlyMemory<byte> data, SocketFrameWriter writer, CancellationToken ct)
	{
		ConnectionScope scope = (ConnectionScope)connection.State;
		if (dumpRawReads)
		{
			log.Dump(connection.Id, "C2S", "channel", "raw-read", data.Span);
		}
		foreach (ChannelFrame item in scope.Splitter.Feed(data.Span))
		{
			scope.State.NoteSeen($"{item.Dialect}:{item.MsgNo}");
			if (item.Dialect == ChannelDialect.Unknown)
			{
				log.Write(LogLevel.Warn, "CHANNEL", $"无法识别的字节 {item.Raw.Length}B（三种已知头都不匹配），已转储；不回应", connection.Id);
				log.Dump(connection.Id, "C2S", "channel", "unknown-frame", item.Raw);
				continue;
			}
			log.Write(LogLevel.Info, "CHANNEL", $"收到 {item.Describe()} {ChannelMsg.Describe(item.MsgNo)} body={item.Body.Length}B", connection.Id);
			log.Dump(connection.Id, "C2S", "channel", $"frame msg={item.MsgNo}", item.Raw);
			await dispatcher.DispatchAsync(scope.State, item, ct).ConfigureAwait(continueOnCapturedContext: false);
		}
		if (scope.State.Sink is BatchPacketSink batchPacketSink)
		{
			await batchPacketSink.FlushAsync(ct).ConfigureAwait(continueOnCapturedContext: false);
		}
	}

	public Task OnDisconnectedAsync(Connection connection)
	{
		if (!(connection.State is ConnectionScope connectionScope))
		{
			return Task.CompletedTask;
		}
		byte[] array = connectionScope.Splitter.TakePending();
		if (array.Length != 0)
		{
			log.Write(LogLevel.Warn, "CHANNEL", $"断开时残留 {array.Length}B 未成帧字节", connection.Id);
			log.Dump(connection.Id, "C2S", "channel", "pending-at-close", array);
		}
		string seen = string.Join(", ", connectionScope.State.Seen);
		if (connectionScope.State.SeenOmitted > 0)
		{
			seen += $", ... (+{connectionScope.State.SeenOmitted} more)";
		}
		log.Write(LogLevel.Info, "CHANNEL", $"连接结束 seen=[{seen}] packets={connectionScope.State.SeenTotal} scriptSent={connectionScope.State.ScriptSent} {connectionScope.Session}", connection.Id);
		connectionScope.Session.Detach();
		sessions.RemoveIfDetached(connectionScope.Session);
		return Task.CompletedTask;
	}
}
