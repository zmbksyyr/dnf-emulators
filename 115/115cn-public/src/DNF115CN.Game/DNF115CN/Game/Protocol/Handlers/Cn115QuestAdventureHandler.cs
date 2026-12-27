using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115QuestAdventureHandler(ushort op, Cn115QuestAdventure adventure, IGameMessageHandler? fallback) : IGameMessageHandler
{
	public Cn115QuestAdventure Adventure => adventure;

	public byte Category => 1;

	public ushort OpCode => op;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (op == 37 && await adventure.QueueRelayLoadAsync(connection, frame, ct)) return;
		if (!(await adventure.HandleAsync(connection, op, frame, ct)) && fallback != null)
		{
			await fallback.HandleAsync(connection, frame, ct);
		}
	}
}
