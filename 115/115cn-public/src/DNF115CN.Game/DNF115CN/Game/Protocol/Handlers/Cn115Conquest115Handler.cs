using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115Conquest115Handler(ushort opcode, Cn115Conquest115Preparation preparation, IGameMessageHandler? fallback = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!await preparation.HandleRequestAsync(c, opcode, frame, ct).ConfigureAwait(false) && fallback != null)
		{
			await fallback.HandleAsync(c, frame, ct).ConfigureAwait(false);
		}
	}
}
