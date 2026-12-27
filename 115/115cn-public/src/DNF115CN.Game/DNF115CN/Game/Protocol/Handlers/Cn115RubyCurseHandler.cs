using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115RubyCurseHandler(ushort opcode, Cn115RubyCursePreparation ruby) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return ruby.HandleAccountAsync(c, opcode, frame, ct);
	}
}
