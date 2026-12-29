using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115RandomBoxHandler(Cn115RandomBoxes boxes) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 27;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return boxes.HandleAsync(OpCode, connection, frame, ct);
	}
}
