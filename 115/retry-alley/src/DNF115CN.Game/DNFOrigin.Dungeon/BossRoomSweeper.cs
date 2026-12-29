using System;
using System.Collections.Generic;
using System.Linq;

namespace DNFOrigin.Dungeon;

public enum SweepSkipReason
{
    None = 0,
    BossItself = 1,
    AlreadyDead = 2,
    Passive = 3,
    NonBlocking = 4,
    OtherBoss = 5,
    Cap = 6,
}

public sealed record SweepTarget(ushort Actor, uint Monster, BossVerdict Verdict, bool ClearSignal, int RowCount)
{
    public bool CarriesDrops => RowCount > 0;
}

public sealed record SweepSkip(ushort Actor, uint Monster, SweepSkipReason Reason);

public sealed record SweepExecution(
    bool Enabled,
    IReadOnlyList<SweepTarget> Retired,
    IReadOnlyList<SweepSkip> Skipped,
    SendPlan Plan,
    bool RoomClearAfter,
    bool ClearSignalsAllDead,
    int DeadBefore,
    int DeadAfter)
{
    public static SweepExecution Disabled(bool roomClearAfter, bool signalsAllDead, int deadCount) => new SweepExecution(
        Enabled: false,
        Array.Empty<SweepTarget>(),
        Array.Empty<SweepSkip>(),
        SendPlan.Empty,
        roomClearAfter,
        signalsAllDead,
        deadCount,
        deadCount);

    public int RetiredCount => Retired.Count;

    public int CappedCount => Skipped.Count(s => s.Reason == SweepSkipReason.Cap);
}

/// <summary>
/// Feature C. A boss death retires the rest of its room: every remaining actor is marked
/// dead in the run state and gets a death notification, so the caller's normal
/// <c>TryClear</c> closes the room on the same dispatch.
///
/// This path never rolls rewards. It only re-emits rows that were already rolled and are
/// still pending (the <c>pendingDrops</c> callback), which is why a swept monster cannot
/// produce a second payout.
/// </summary>
public static class BossRoomSweeper
{
    /// <summary>The remaining actors of a room: records that are not dead and not non blocking props.</summary>
    public static RoomActor[] Remaining(RoomActor[] room, ISet<ushort> dead)
    {
        ArgumentNullException.ThrowIfNull(room);
        ArgumentNullException.ThrowIfNull(dead);

        List<RoomActor> remaining = new List<RoomActor>(room.Length);
        for (int i = 0; i < room.Length; i++)
        {
            RoomActor actor = room[i];
            if (dead.Contains(actor.Id) || actor.NonBlocking)
            {
                continue;
            }

            remaining.Add(actor);
        }

        return remaining.ToArray();
    }

    public static SweepExecution Execute(
        ushort bossActor,
        RoomActor[] room,
        ISet<ushort> dead,
        ReadOnlySpan<byte> trailer,
        DungeonTimingOptions options,
        BossHints hints = default,
        Func<ushort, IReadOnlyList<DropRow>?>? pendingDrops = null)
    {
        ArgumentNullException.ThrowIfNull(room);
        ArgumentNullException.ThrowIfNull(dead);
        ArgumentNullException.ThrowIfNull(options);

        int deadBefore = dead.Count;
        bool signalsBefore = ClearSignalsAllDead(room, dead);
        bool clearBefore = RoomIsClear(room, dead);

        if (!options.Enabled || !options.BossClearRoom)
        {
            return SweepExecution.Disabled(clearBefore, signalsBefore, deadBefore);
        }

        List<SweepTarget> retired = new List<SweepTarget>();
        List<SweepSkip> skipped = new List<SweepSkip>();
        List<OutboundFrame> frames = new List<OutboundFrame>();
        int rowCount = 0;

        for (int i = 0; i < room.Length; i++)
        {
            RoomActor actor = room[i];
            if (actor.Id == bossActor)
            {
                skipped.Add(new SweepSkip(actor.Id, actor.Monster, SweepSkipReason.BossItself));
                continue;
            }

            if (dead.Contains(actor.Id))
            {
                skipped.Add(new SweepSkip(actor.Id, actor.Monster, SweepSkipReason.AlreadyDead));
                continue;
            }

            if (actor.IsPassive)
            {
                skipped.Add(new SweepSkip(actor.Id, actor.Monster, SweepSkipReason.Passive));
                continue;
            }

            if (actor.NonBlocking && !(options.BossSweepClearSignals && actor.ClearSignal))
            {
                skipped.Add(new SweepSkip(actor.Id, actor.Monster, SweepSkipReason.NonBlocking));
                continue;
            }

            BossVerdict verdict = BossRule.Judge(actor, hints);
            if ((verdict != BossVerdict.None || actor.IsBossKind) && !options.BossSweepOtherBosses)
            {
                skipped.Add(new SweepSkip(actor.Id, actor.Monster, SweepSkipReason.OtherBoss));
                continue;
            }

            if (retired.Count >= options.BossSweepMaxActors)
            {
                skipped.Add(new SweepSkip(actor.Id, actor.Monster, SweepSkipReason.Cap));
                continue;
            }

            dead.Add(actor.Id);

            IReadOnlyList<DropRow>? pending = pendingDrops?.Invoke(actor.Id);
            SendPlan single = pending is { Count: > 0 }
                ? DungeonTiming.PlanDeathDrops(actor.Id, pending, boss: false, trailer, options)
                : new SendPlan(
                    new[] { new OutboundFrame(DeathNotifyWriter.Opcode, DeathNotifyWriter.DeathOnly(actor.Id, trailer), false, 0) },
                    0);

            for (int f = 0; f < single.Frames.Count; f++)
            {
                OutboundFrame frame = single.Frames[f];
                int delay = frame.DelayBeforeMs;
                if (f == 0 && frames.Count > 0)
                {
                    delay = options.BossSweepPaceMs;
                }

                frames.Add(frame with { DelayBeforeMs = delay });
            }

            rowCount += single.RowCount;
            retired.Add(new SweepTarget(actor.Id, actor.Monster, verdict, actor.ClearSignal, single.RowCount));
        }

        return new SweepExecution(
            Enabled: true,
            retired,
            skipped,
            new SendPlan(frames, rowCount),
            RoomIsClear(room, dead),
            ClearSignalsAllDead(room, dead),
            deadBefore,
            dead.Count);
    }

    /// <summary>Mirror of the shipping RoomClear() record scan: every record dead or non blocking.</summary>
    public static bool RoomIsClear(RoomActor[] room, ISet<ushort> dead)
    {
        for (int i = 0; i < room.Length; i++)
        {
            RoomActor actor = room[i];
            if (!dead.Contains(actor.Id) && !actor.NonBlocking)
            {
                return false;
            }
        }

        return room.Length > 0;
    }

    /// <summary>Mirror of the shipping clear-signal condition used by TryClear().</summary>
    public static bool ClearSignalsAllDead(RoomActor[] room, ISet<ushort> dead)
    {
        bool any = false;
        for (int i = 0; i < room.Length; i++)
        {
            RoomActor actor = room[i];
            if (!actor.ClearSignal)
            {
                continue;
            }

            any = true;
            if (!dead.Contains(actor.Id))
            {
                return false;
            }
        }

        return any;
    }
}
