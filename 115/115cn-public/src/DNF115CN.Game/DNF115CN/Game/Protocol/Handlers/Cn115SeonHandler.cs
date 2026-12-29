using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SeonHandler(ushort opcode, IReadOnlyList<Cn115SeonPreparation> families, IGameMessageHandler? fallback = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		Cn115SeonPreparation preparation = families.SingleOrDefault((Cn115SeonPreparation p) => p.Owns(c));
		if (preparation != null)
		{
			if (opcode == preparation.StartCommand)
			{
				await preparation.HandleStartAsync(c, frame, ct);
				return;
			}
			bool flag = opcode == 1736;
			if (flag)
			{
				flag = await preparation.HandleAbandonAsync(c, frame, ct);
			}
			if (flag)
			{
				return;
			}
			flag = opcode == 13;
			if (flag)
			{
				flag = await preparation.HandleLeaveAsync(c, frame, ct);
			}
			if (flag || await preparation.HandleBattleRequestAsync(c, opcode, frame, ct))
			{
				return;
			}
		}
		if (fallback != null)
		{
			await fallback.HandleAsync(c, frame, ct);
		}
	}
}
