using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115PartyInvitationHandler(ushort opcode, Cn115PartyInvitations invitations) : IGameMessageHandler
{
	public byte Category => 1;

	public ushort OpCode => opcode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return invitations.HandleAsync(connection, opcode, frame, ct);
	}
}
