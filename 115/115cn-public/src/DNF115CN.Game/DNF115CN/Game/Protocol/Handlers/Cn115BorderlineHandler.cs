#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115BorderlineHandler(ushort opcode, Cn115BorderlineRuntime runtime, IGameMessageHandler? fallback = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (await runtime.HandleCommandAsync(connection, opcode, frame, ct).ConfigureAwait(false))
		{
			return;
		}
		if (fallback != null)
		{
			await fallback.HandleAsync(connection, frame, ct).ConfigureAwait(false);
		}
	}
}
