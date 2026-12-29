using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Server.Hosting;

public interface IConnectionHandler
{
	ListenerRole Role { get; }

	Task OnConnectedAsync(Connection connection, SocketFrameWriter writer, CancellationToken ct);

	Task OnDataAsync(Connection connection, ReadOnlyMemory<byte> data, SocketFrameWriter writer, CancellationToken ct);

	Task OnDisconnectedAsync(Connection connection);
}
