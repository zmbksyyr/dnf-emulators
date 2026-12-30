using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public interface ICn115RaidModule : IAsyncDisposable
{
	byte RaidId { get; }

	IReadOnlyCollection<ushort> CommandOpcodes { get; }

	bool Owns(GameConnectionState connection);

	Cn115RaidDirectory.Limits Limits(RaidCommandCn115.CreateRequest request);

	IReadOnlyList<PvfModernRaidCatalog.EntryCost> EntryCosts(RaidCommandCn115.CreateRequest request);

	Task HandleAsync(GameConnectionState connection, ushort opcode, ReadOnlyMemory<byte> frame, CancellationToken ct);

	Task ReconcileAsync(GameConnectionState connection, CancellationToken ct);

	Task DisconnectAsync(GameConnectionState connection);

	Task ReleasePreviousChannelAsync(GameConnectionState connection, ushort sequence, byte[] identity, CancellationToken ct);
}
