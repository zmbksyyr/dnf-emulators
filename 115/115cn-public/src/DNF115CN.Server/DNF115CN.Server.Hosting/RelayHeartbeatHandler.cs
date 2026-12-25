using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Server.Hosting;

// Clients open this TCP port when they join a party and only send heartbeats: the finished server never answered.
public sealed class RelayHeartbeatHandler : IConnectionHandler
{
	public ListenerRole Role => ListenerRole.Game;

	public Task OnConnectedAsync(Connection connection, SocketFrameWriter writer, CancellationToken ct)
	{
		return Task.CompletedTask;
	}

	public Task OnDataAsync(Connection connection, ReadOnlyMemory<byte> data, SocketFrameWriter writer, CancellationToken ct)
	{
		return Task.CompletedTask;
	}

	public Task OnDisconnectedAsync(Connection connection)
	{
		return Task.CompletedTask;
	}
}
