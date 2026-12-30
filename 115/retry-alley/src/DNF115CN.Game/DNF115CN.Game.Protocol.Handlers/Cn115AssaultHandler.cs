using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115AssaultHandler(Cn115AssaultPreparation assault) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 1539;

	public Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return assault.HandleSelectionAsync(c, frame, ct);
	}
}
