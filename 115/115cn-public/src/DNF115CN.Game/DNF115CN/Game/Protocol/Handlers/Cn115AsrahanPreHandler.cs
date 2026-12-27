using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115AsrahanPreHandler(ushort opcode, Cn115AsrahanPrePreparation preparation, IGameMessageHandler? fallback = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!(await preparation.HandleRequestAsync(c, opcode, frame, ct)) && fallback != null)
		{
			await fallback.HandleAsync(c, frame, ct);
		}
	}
}
