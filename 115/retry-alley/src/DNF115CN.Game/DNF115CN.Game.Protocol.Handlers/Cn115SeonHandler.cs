using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115SeonHandler(ushort opcode, IReadOnlyList<Cn115SeonPreparation> families, IGameMessageHandler? fallback = null, IProtocolLog? log = null) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public async Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
        if (opcode == NoblesseDuskStartRequestCn115.OpCode
            && !NoblesseDuskStartRequestCn115.TryReadFrame(frame.Span))
        {
            log?.Write(ProtocolLogLevel.Warn, "SEON", $"C2084 rejected geometry frameLength={frame.Length}", c.ConnectionId);
            return;
        }
        Cn115SeonPreparation preparation = families.SingleOrDefault((Cn115SeonPreparation p) => p.Owns(c));
        if (opcode == NoblesseDuskStartRequestCn115.OpCode)
        {
            log?.Write(ProtocolLogLevel.Info, "SEON", $"C2084 geometry=valid matchedParty={preparation?.StartCommand == opcode} state={c.Session.State}", c.ConnectionId);
        }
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
