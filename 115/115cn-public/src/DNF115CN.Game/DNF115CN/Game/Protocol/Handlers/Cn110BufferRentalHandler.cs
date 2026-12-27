using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn110BufferRentalHandler(ushort opcode, Cn110BufferRentalService service) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return service.HandleAsync(connection, opcode, frame, ct);
	}
}
