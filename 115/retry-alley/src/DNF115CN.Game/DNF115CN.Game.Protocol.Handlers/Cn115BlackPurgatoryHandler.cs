using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115BlackPurgatoryHandler(ushort opcode, Cn115BlackPurgatoryPreparation preparation, IGameMessageHandler? fallback = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (preparation.Owns(c))
		{
			if (opcode == 1852)
			{
				await preparation.HandleStartAsync(c, frame, ct);
				return;
			}
			if (await preparation.HandleActionAsync(c, opcode, frame, ct))
			{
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
