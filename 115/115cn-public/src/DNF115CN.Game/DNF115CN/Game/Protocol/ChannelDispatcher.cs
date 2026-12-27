using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Protocol.Channel;
using DNF115CN.Protocol.Framing;

namespace DNF115CN.Game.Protocol;

public sealed class ChannelDispatcher
{
	private readonly Dictionary<int, IChannelMessageHandler> _handlers = new Dictionary<int, IChannelMessageHandler>();

	private readonly IProtocolLog _log;

	public IReadOnlyCollection<int> RegisteredMessages => _handlers.Keys;

	public ChannelDispatcher(ChannelServices services)
		: this(services.Log, new ConnectHandler(services), new CheckScriptHandler(services), new GetScriptHandler(services), new AskChannelInfoHandler(services), new AskChannelInfoNewHandler(services), new UpdateChannelInfoHandler(services))
	{
	}

	public ChannelDispatcher(IProtocolLog log, params IChannelMessageHandler[] handlers)
	{
		_log = log;
		foreach (IChannelMessageHandler handler in handlers)
		{
			Register(handler);
		}
	}

	public void Register(IChannelMessageHandler handler)
	{
		if (!_handlers.TryAdd(handler.MessageNo, handler))
		{
			throw new InvalidOperationException($"消息号 {handler.MessageNo} 已经注册给 {_handlers[handler.MessageNo].GetType().Name}");
		}
	}

	public async Task<bool> DispatchAsync(ChannelConnectionState connection, ChannelFrame frame, CancellationToken ct)
	{
		if (!_handlers.TryGetValue(frame.MsgNo, out IChannelMessageHandler value))
		{
			_log.Write(ProtocolLogLevel.Warn, "CHANNEL", $"消息号 {frame.MsgNo}({ChannelMsg.Describe(frame.MsgNo)}) 没有注册 handler，只记录不回应", connection.ConnectionId);
			return false;
		}
		await value.HandleAsync(connection, frame, ct).ConfigureAwait(continueOnCapturedContext: false);
		return true;
	}
}
