using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

// C13 for an ordinary roster, added after 1.0.3. As in the finished server nobody leaves from inside a dungeon or the
// dungeon list. Everything else stays with the handler it had.
public sealed class Cn115PartyLeaveHandler(Cn115PartyCreateHandler party, IGameMessageHandler fallback) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => 13;

	public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		if (connection.QuestAdventure != null || connection.QuestDungeonMenu || !(await party.LeaveAsync(connection, acknowledge: true, ct)))
		{
			await fallback.HandleAsync(connection, frame, ct);
		}
	}
}
