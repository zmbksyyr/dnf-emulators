using System.Threading;
using System.Threading.Tasks;

namespace DNFOrigin.Dungeon;

/// <summary>
/// Pauses the patched handler observes between phases. Each helper re-reads the environment
/// so a switch takes effect on the next kill instead of the next restart. All helpers are
/// no-ops when their switch is off, which keeps the rolled-back path byte-for-byte equal to
/// the shipping order.
/// </summary>
public static class DungeonPacing
{
    /// <summary>Feature B: pause between the reward phases of a room that is about to clear.</summary>
    public static Task ClearPhaseAsync(bool clearing, CancellationToken ct)
    {
        if (!clearing)
        {
            return Task.CompletedTask;
        }

        DungeonTimingOptions options = DungeonTimingOptions.FromEnvironment();
        if (!options.Enabled || !options.ClearBatch || options.ClearPaceMs <= 0)
        {
            return Task.CompletedTask;
        }

        return Task.Delay(options.ClearPaceMs, ct);
    }

    /// <summary>Feature B: pause between two replayed death notifications of one room.</summary>
    public static Task ReplayFrameAsync(CancellationToken ct)
    {
        DungeonTimingOptions options = DungeonTimingOptions.FromEnvironment();
        if (!options.Enabled || !options.ClearBatch || options.ClearPaceMs <= 0)
        {
            return Task.CompletedTask;
        }

        return Task.Delay(options.ClearPaceMs, ct);
    }

    /// <summary>Feature A: pause between two ground-row bodies of the same death.</summary>
    public static Task DropChunkAsync(CancellationToken ct)
    {
        DungeonTimingOptions options = DungeonTimingOptions.FromEnvironment();
        if (!options.Enabled || !options.DropOnDeath || options.DropPaceMs <= 0)
        {
            return Task.CompletedTask;
        }

        return Task.Delay(options.DropPaceMs, ct);
    }
}
