using System;
using System.Collections.Generic;

namespace DNFOrigin.Dungeon;

/// <summary>One monster whose ground rows have to go out, used by the replay planner.</summary>
public readonly record struct DeathEntry(ushort Actor, IReadOnlyList<DropRow> Rows, bool Boss = false);

/// <summary>
/// Pure planning entry points. Every method returns the frames to write and the pauses
/// between them; nothing here touches a socket, a database, or the game assembly.
/// </summary>
public static class DungeonTiming
{
    /// <summary>
    /// Feature A. Plans the opcode 38 bodies for one death.
    ///
    /// Vanilla (switch off): one body carrying up to 255 rows, exactly like the shipping
    /// <c>SendGroundDeath</c> chunking.
    /// Patched: rows are cut into <see cref="DungeonTimingOptions.DropChunkRows"/> slices
    /// so the client never has to decode a 50 KB notification in one frame, with
    /// <see cref="DungeonTimingOptions.DropPaceMs"/> between slices.
    /// </summary>
    public static SendPlan PlanDeathDrops(
        ushort actor,
        IReadOnlyList<DropRow> rows,
        bool boss,
        ReadOnlySpan<byte> trailer,
        DungeonTimingOptions options)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(options);

        if (rows.Count == 0)
        {
            return new SendPlan(
                new[] { new OutboundFrame(DeathNotifyWriter.Opcode, DeathNotifyWriter.DeathOnly(actor, trailer), false, 0) },
                0);
        }

        bool chunked = options.Enabled && options.DropOnDeath;
        int rowsPerPacket = chunked ? options.DropChunkRows : DeathNotifyWriter.MaxRowsPerPacket;
        int pace = chunked ? options.DropPaceMs : 0;

        List<OutboundFrame> frames = new List<OutboundFrame>((rows.Count + rowsPerPacket - 1) / rowsPerPacket);
        int emitted = 0;
        for (int start = 0; start < rows.Count; start += rowsPerPacket)
        {
            int count = Math.Min(rowsPerPacket, rows.Count - start);
            DropRow[] slice = new DropRow[count];
            for (int i = 0; i < count; i++)
            {
                slice[i] = rows[start + i];
            }

            byte[] body = DeathNotifyWriter.DeathWithDrops(actor, slice, boss, trailer);
            frames.Add(new OutboundFrame(DeathNotifyWriter.Opcode, body, true, emitted == 0 ? 0 : pace));
            emitted++;
        }

        return new SendPlan(frames, rows.Count);
    }

    /// <summary>
    /// Feature B. Plans a room replay (reconnect, revisit, deferred base deaths): one body
    /// per monster, paced so the client is not asked to decode a whole room in one tick.
    /// Switch off keeps the shipping fire-as-fast-as-possible order.
    /// </summary>
    public static SendPlan PlanReplay(
        IReadOnlyList<DeathEntry> entries,
        ReadOnlySpan<byte> trailer,
        DungeonTimingOptions options)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(options);

        if (entries.Count == 0)
        {
            return SendPlan.Empty;
        }

        bool paced = options.Enabled && options.ClearBatch;
        int pace = paced ? options.ClearPaceMs : 0;

        List<OutboundFrame> frames = new List<OutboundFrame>(entries.Count);
        int rowCount = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            DeathEntry entry = entries[i];
            SendPlan single = PlanDeathDrops(entry.Actor, entry.Rows, entry.Boss, trailer, options);
            for (int f = 0; f < single.Frames.Count; f++)
            {
                OutboundFrame frame = single.Frames[f];
                int delay = frame.DelayBeforeMs;
                if (i > 0 && f == 0)
                {
                    delay = pace;
                }

                frames.Add(frame with { DelayBeforeMs = delay });
            }

            rowCount += single.RowCount;
        }

        return new SendPlan(frames, rowCount);
    }

    /// <summary>Convenience wrapper returning only the actor ids the plan will notify.</summary>
    public static ushort[] NotifiedActors(SendPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ushort[] actors = new ushort[plan.Frames.Count];
        for (int i = 0; i < plan.Frames.Count; i++)
        {
            actors[i] = DeathNotifyWriter.ReadActor(plan.Frames[i].Body);
        }

        return actors;
    }
}
