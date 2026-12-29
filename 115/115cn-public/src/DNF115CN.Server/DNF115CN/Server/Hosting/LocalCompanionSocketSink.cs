#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Server.Hosting;

// Loopback auxiliary socket listener on 127.0.0.1 so the local client connects cleanly without timeout.
public sealed class LocalCompanionSocketSink : IConnectionHandler
{
	public ListenerRole Role => ListenerRole.Game;

	public Task OnConnectedAsync(Connection connection, SocketFrameWriter writer, CancellationToken ct) =>
		Task.CompletedTask;

	public Task OnDataAsync(Connection connection, ReadOnlyMemory<byte> data, SocketFrameWriter writer, CancellationToken ct) =>
		Task.CompletedTask;

	public Task OnDisconnectedAsync(Connection connection) =>
		Task.CompletedTask;
}
