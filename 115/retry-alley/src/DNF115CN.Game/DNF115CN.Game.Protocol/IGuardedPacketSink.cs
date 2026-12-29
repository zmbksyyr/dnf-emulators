using System;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>Checks a frame's lifetime at the transport serialization boundary, after any write gap.
/// Once writing starts, cancellation must finish the frame or close the transport.</summary>
public interface IGuardedPacketSink : IPacketSink
{
    Task<bool> SendGuardedAsync(ReadOnlyMemory<byte> frame, string description,
        Func<bool> isCurrent, CancellationToken ct);
}
