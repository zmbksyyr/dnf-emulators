using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115TotalWarLeaveHandler(Cn115TotalWarPreparation preparation) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 13;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return preparation.HandleLeaveAsync(connection, frame, ct);
	}
}
