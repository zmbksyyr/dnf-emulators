using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115LegacyRaidStartHandler(Cn115LegacyRaidPreparation preparation) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 658;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return preparation.HandleAsync(connection, OpCode, frame, ct);
	}
}
