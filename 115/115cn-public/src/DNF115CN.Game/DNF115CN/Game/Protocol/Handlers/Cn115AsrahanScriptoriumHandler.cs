using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115AsrahanScriptoriumHandler(ushort opcode, Cn115AsrahanScriptoriumPreparation preparation) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		await preparation.HandleBattleRequestAsync(c, opcode, frame, ct);
	}
}
