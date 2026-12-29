using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115DanjinJarHandler(Cn115RandomBoxes boxes) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 2040;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return boxes.HandleAsync(OpCode, connection, frame, ct);
	}
}
