using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115MeisterHandler(ushort opcode, Cn115MeisterPreparation preparation, IGameMessageHandler? fallback = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (opcode == 1987)
		{
			await preparation.HandleStartAsync(c, frame, ct);
		}
		else if (opcode == 1736)
		{
			if (!(await preparation.HandleAbandonAsync(c, frame, ct)) && fallback != null)
			{
				await fallback.HandleAsync(c, frame, ct);
			}
		}
		else if (opcode == 13)
		{
			if (!(await preparation.HandleLeaveAsync(c, frame, ct)) && fallback != null)
			{
				await fallback.HandleAsync(c, frame, ct);
			}
		}
		else
		{
			await preparation.HandleBattleRequestAsync(c, opcode, frame, ct);
		}
	}
}
