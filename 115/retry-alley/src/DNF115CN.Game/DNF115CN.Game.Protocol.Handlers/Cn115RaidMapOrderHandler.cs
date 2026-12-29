using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115RaidMapOrderHandler(Cn115LegacyRaidPreparation legacy, Cn115RaidPreparation modern) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1635;

	public Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!legacy.Owns(c))
		{
			return modern.HandleMapOrderAsync(c, frame, ct);
		}
		return legacy.HandleMapOrderAsync(c, frame, ct);
	}
}
