using System;
using System.Collections.Generic;
using DNF115CN.Protocol.Game;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115RaidRecruitmentHandler(ushort opcode, Cn115RaidRecruitment recruitment) : IGameMessageHandler
{
	// These are the dedicated recruitment routes. Party invitation callbacks
	// still use the existing OtherMode path; they are not re-registered here.
	public static IReadOnlyList<ushort> RequestOpCodes { get; } = Array.AsReadOnly<ushort>(
	[
		RaidCommandCn115.Query, RaidCommandCn115.Create, RaidCommandCn115.Leave,
		RaidCommandCn115.Formation, RaidCommandCn115.Search, RaidCommandCn115.Inspect,
		RaidApplicationCn115.Apply
	]);

	public byte Category => 1;

	public ushort OpCode => opcode;

	public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
	{
		return recruitment.HandleAsync(connection, opcode, frame, ct);
	}
}
