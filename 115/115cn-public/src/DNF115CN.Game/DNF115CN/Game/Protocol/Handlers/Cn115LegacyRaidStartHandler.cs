using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115LegacyRaidStartHandler(Cn115LegacyRaidPreparation preparation) : IGameMessageHandler
{
	public Func<GameConnectionState, ushort, ReadOnlyMemory<byte>, CancellationToken, Task<bool>>? FallbackAsync { get; set; }

	public byte Category => 1;

	public ushort OpCode => 658;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (FallbackAsync != null && await FallbackAsync(connection, OpCode, frame, ct))
		{
			return;
		}
		await preparation.HandleAsync(connection, OpCode, frame, ct);
	}
}
