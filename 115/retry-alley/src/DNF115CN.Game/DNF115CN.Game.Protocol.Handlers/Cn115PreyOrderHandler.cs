using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115PreyOrderHandler(Cn115LegacyRaidPreparation preparation) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1635;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return preparation.HandlePreyOrderAsync(connection, frame, ct);
	}
}
