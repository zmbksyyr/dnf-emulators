using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115BakalBattleHandler(ushort opcode, Cn115RaidPreparation preparation) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (opcode != 2072)
		{
			return preparation.HandleBakalAsync(connection, opcode, frame, ct);
		}
		return preparation.HandleBakalBuffAsync(connection, frame, ct);
	}
}
