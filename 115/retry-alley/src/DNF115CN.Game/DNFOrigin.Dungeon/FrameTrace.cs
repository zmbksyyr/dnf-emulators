using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace DNFOrigin.Dungeon;

/// <summary>
/// Append-only diagnostic trace. Enabled only when <c>DFO_TRACE</c> points at a file, and it
/// never throws: a broken trace path must not break a kill.
///
/// The live test procedure in DUNGEON_TIMING.md reads this file to compare "when the actor
/// died on the server" with "when the client showed the loot".
/// </summary>
public static class FrameTrace
{
    private static readonly object Gate = new object();

    public static void Resolve(string runId, int room, int layer, in DeathResolution resolution)
    {
        Write(
            $"resolve run={runId} room={room} layer={layer} actor={resolution.Actor} " +
            $"kind={resolution.Kind} code={resolution.MonsterCode} kill={resolution.CountsAsKill} " +
            $"drops={resolution.GrantsDrops} note=\"{resolution.Note}\"");
    }

    public static void Death(string runId, int room, int layer, ushort actor, SendPlan plan, string note)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Write(
            $"death run={runId} room={room} layer={layer} actor={actor} frames={plan.PacketCount} " +
            $"rows={plan.RowCount} bytes={plan.BodyBytes} maxFrame={plan.MaxFrameBytes} " +
            $"delay={plan.TotalDelayMs} note={note}");
    }

    public static void Death(string runId, int room, int layer, ushort actor, int frames, int rows, int bytes, string note)
    {
        Write(
            $"death run={runId} room={room} layer={layer} actor={actor} frames={frames} " +
            $"rows={rows} bytes={bytes} note={note}");
    }

    public static void Sweep(string runId, int room, int layer, ushort boss, in SweepExecution sweep)
    {
        if (!sweep.Enabled)
        {
            return;
        }

        Write(
            $"sweep run={runId} room={room} layer={layer} boss={boss} retired={sweep.RetiredCount} " +
            $"capped={sweep.CappedCount} frames={sweep.Plan.PacketCount} rows={sweep.Plan.RowCount} " +
            $"dead={sweep.DeadBefore}->{sweep.DeadAfter} clearAfter={sweep.RoomClearAfter}");
    }

    public static void Note(string message)
    {
        Write("note " + message);
    }

    private static void Write(string line)
    {
        string? path = DungeonTimingOptions.FromEnvironment().TracePath;
        if (path is null)
        {
            return;
        }

        string stamp = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        StringBuilder builder = new StringBuilder(line.Length + 32);
        builder.Append(stamp).Append(' ').Append(line).Append('\n');

        try
        {
            lock (Gate)
            {
                File.AppendAllText(path, builder.ToString(), Encoding.UTF8);
            }
        }
        catch (Exception)
        {
            // Diagnostics must never take a kill down.
        }
    }
}
