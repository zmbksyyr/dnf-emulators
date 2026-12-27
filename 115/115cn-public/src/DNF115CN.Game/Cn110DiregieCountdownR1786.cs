#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// CN 56.0.21.0 emits an empty C166 immediately after the Diregie bootstrap
/// and again when its thirty-second preparation countdown ends. Only the
/// latter owns the transition into the native raid world.
/// </summary>
public static class DiregieCountdownGateR1786
{
    public static readonly TimeSpan MinimumElapsed = TimeSpan.FromSeconds(25);

    public static bool Ready(DateTimeOffset started,DateTimeOffset now) =>
        started != default && now >= started && now-started >= MinimumElapsed;
}

public sealed class Cn110DiregieCountdownHandlerR1786(
    Cn115RaidPreparation preparation) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 166;

    public async Task HandleAsync(GameConnectionState connection,
        ReadOnlyMemory<byte> frame, CancellationToken ct) =>
        await preparation.HandleDiregieCountdownR1786(connection, frame, ct);
}
