using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115FiendWarBossHandler(Cn115LegacyRaidPreparation preparation, ushort opcode = 1546) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		await preparation.HandleBattleRequestAsync(connection, OpCode, frame, ct);
	}
}
