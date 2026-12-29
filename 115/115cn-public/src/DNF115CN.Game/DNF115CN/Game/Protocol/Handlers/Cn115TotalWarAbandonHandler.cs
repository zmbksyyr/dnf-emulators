using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115TotalWarAbandonHandler(Cn115TotalWarPreparation preparation) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1736;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return preparation.HandleAbandonAsync(connection, frame, ct);
	}
}
