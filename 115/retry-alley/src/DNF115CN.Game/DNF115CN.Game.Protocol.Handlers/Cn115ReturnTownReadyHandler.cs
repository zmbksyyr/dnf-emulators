using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115ReturnTownReadyHandler(Cn115SelectCharacterHandler selection) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 120;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return selection.HandleReturnTownReadyAsync(connection, frame, ct);
	}
}
