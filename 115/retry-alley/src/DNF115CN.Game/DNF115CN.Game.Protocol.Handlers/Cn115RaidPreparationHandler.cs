using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115RaidPreparationHandler(Cn115RaidPreparation preparation) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 2089;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return preparation.HandleAsync(connection, frame, ct);
	}
}
