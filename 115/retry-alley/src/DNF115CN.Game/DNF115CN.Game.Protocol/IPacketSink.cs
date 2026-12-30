using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public interface IPacketSink
{
	Task SendAsync(ReadOnlyMemory<byte> frame, string description, CancellationToken ct);
}
