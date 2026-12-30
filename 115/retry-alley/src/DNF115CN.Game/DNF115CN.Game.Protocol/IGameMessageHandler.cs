using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public interface IGameMessageHandler
{
	byte Category { get; }

	ushort OpCode { get; }

	Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct);
}
