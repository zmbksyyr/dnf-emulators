using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115LegionLeaveHandler(Cn115LegionPreparation preparation, IGameMessageHandler fallback) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 13;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!(await preparation.TryLeaveRecruitmentAsync(connection, frame, ct)))
		{
			await fallback.HandleAsync(connection, frame, ct);
		}
	}
}
