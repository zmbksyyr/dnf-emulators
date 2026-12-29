using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115QuestAdventureHandler(ushort op, Cn115QuestAdventure adventure, IGameMessageHandler? fallback) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => op;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (!(await adventure.HandleAsync(connection, op, frame, ct)) && fallback != null)
		{
			await fallback.HandleAsync(connection, frame, ct);
		}
	}
}
